using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    // ---------- property access ----------

    private TypeSymbol? PrepareReceiver(Expression objNode, TypeSymbol ot, bool isOptional, ref bool shortCircuited)
    {
        if (ot.Kind == TypeKind.Any || ot.IsError)
        {
            return ot;
        }

        if (isOptional)
        {
            shortCircuited = true;
            var nn = RemoveNullish(ot);
            // `void | T` under `?.` is `T`: what returned nothing returned undefined
            if (nn.Kind == TypeKind.Union && Store.Constituents(nn).Any(x => x.Kind == TypeKind.Void))
            {
                nn = Store.Union(Store.Constituents(nn).Where(x => x.Kind != TypeKind.Void));
            }

            return nn.Kind == TypeKind.Never ? ot : nn;
        }

        if (shortCircuited)
        {
            ot = RemoveUndefinedOnly(ot);
        }

        if (HasNullish(ot))
        {
            string name = ExprText(objNode);
            bool hasNull = Store.Constituents(ot).Any(x => x.Kind == TypeKind.Null), hasUndef = Store.Constituents(ot).Any(x => x.Kind is TypeKind.Undefined or TypeKind.Void);
            string what = hasNull && hasUndef ? "null' or 'undefined" : hasNull ? "null" : "undefined";
            string subject = name == "Object" ? "Object" : $"'{name}'";
            Err(hasNull && hasUndef ? "TS18049" : hasNull ? "TS18047" : "TS18048", $"{subject} is possibly '{what}'.", objNode);
            var rest = RemoveNullish(ot);
            return rest.Kind == TypeKind.Never ? Store.Error : rest;
        }

        if (ot.Kind == TypeKind.Unknown)
        {
            Err("TS18046", $"'{ExprText(objNode)}' is of type 'unknown'.", objNode);
            return null;
        }

        return ot;
    }

    private TypeSymbol RemoveUndefinedOnly(TypeSymbol t) => t.Kind == TypeKind.Undefined ? t : Store.Union(Store.Constituents(t).Where(x => x.Kind != TypeKind.Undefined));

    private static string MemberName(Expression prop) => prop is PrivateIdentifier p ? "#" + p.Name : ((Identifier)prop).Name;

    private TypeSymbol CheckMember(MemberExpression m)
    {
        if (m.Object is SuperExpression)
        {
            return CheckSuperMember(m);
        }

        if (m.Property is Identifier { Name: "push" or "unshift" or "length" })
        {
            _arrayOperands.Add(Unparen(m.Object));
        }

        var ot0 = CheckExpr(m.Object, null);
        bool sc = _shortCircuited.Contains(m.Object);
        var ot = PrepareReceiver(m.Object, ot0, m.IsOptional, ref sc);
        if (ot is null)
        {
            return Store.Error;
        }

        if (ot.Kind == TypeKind.Any || ot.IsError)
        {
            if (sc)
            {
                _shortCircuited.Add(m);
            }

            return ot;
        }

        string name = MemberName(m.Property);
        ot = ArrayUnionView(ot, name);
        if (ReferenceEquals(ot, _globalObject) && Store.FindProperty(ot, name) is null && Session.Symbols?.ResolveGlobal(name) is { } hosted)
        {
            return hosted;
        }

        var r = PropertyOf(ot, name, m.Property, m, write: false);
        var t = r;
        if (RefKey(m) is { } key && _ctx.Flow.Narrowed.TryGetValue(key, out var narrowed))
        {
            t = narrowed;
        }

        if (sc)
        {
            _shortCircuited.Add(m);
            t = Store.Union(t, Store.Undefined);
        }

        return t;
    }

    /// <summary>
    /// A union of arrays as one array of all their elements, for the methods that take a callback. The signatures of <c>string[] | number[]</c>
    /// cannot be called together, but running the callback over <c>string | number</c> elements is sound. Methods that put values in keep the union.
    /// </summary>
    private TypeSymbol ArrayUnionView(TypeSymbol t, string name)
    {
        if (t.Kind != TypeKind.Union
            || name is not ("map" or "flatMap" or "filter" or "find" or "findLast" or "findIndex" or "findLastIndex" or "some" or "every" or "forEach" or "reduce" or "reduceRight" or "sort" or "toSorted"))
        {
            return t;
        }

        var elements = new List<TypeSymbol>();
        bool isReadonly = false;
        foreach (var part in Store.Constituents(t))
        {
            if ((part.ArrayElementType ?? ArrayElementViaBases(part)) is not { } element)
            {
                return t;
            }

            elements.Add(element);
            isReadonly |= TypeStore.IsReadonlyArrayReference(part) || part.IsReadonlyTuple;
        }

        if (elements.Distinct().Count() < 2)
        {
            return t;
        }

        var all = Store.Union(elements);
        return isReadonly ? Store.ReadonlyArrayOf(all) : Store.ArrayOf(all);
    }

    /// <summary>Property type of a receiver, reporting a missing property or an inaccessible one.</summary>
    private TypeSymbol PropertyOf(TypeSymbol ot, string name, Node nameNode, Node at, bool write)
    {
        var member = Store.FindProperty(ot, name);
        if (Session.Symbols is { } symbols && (member is null || ot.Kind is TypeKind.Class or TypeKind.Interface))
        {
            var child = symbols.ResolveMember(ot, name, member);
            if (child is not null)
            {
                // a refined member still has the access its class declared
                if (member is not null)
                {
                    _memberOf[at] = member;
                    CheckAccess(member, nameNode, name);
                }

                return child;
            }
        }

        if (ot.Kind == TypeKind.Tuple && name == "length")
        {
            var lenMember = Store.FindProperty(Store.Apparent(ot)!, "length");
            return lenMember?.Type ?? Store.Number;
        }

        // a private name means the one the enclosing class declares, even where a subclass has its own of the same spelling
        if (member is { IsPrivateName: true, Owner: { } owns } && _ctx.Classes.LastOrDefault(c => TypeStore.DerivesFrom(owns, c) && c.OwnMembers.Any(x => x.Name == name)) is { } lexical)
        {
            member = lexical.OwnMembers.First(x => x.Name == name);
        }

        if (member is null)
        {
            ReportMissingProperty(ot, name, nameNode);
            return Store.Error;
        }

        _memberOf[at] = member;
        CheckAccess(member, nameNode, name);
        var type = Store.MemberTypeFor(member, ot);
        if (member.IsOptional && !write)
        {
            type = Store.Union(type, Store.Undefined);
        }

        if (!write && member.Owner is { } owner && owner.Kind == TypeKind.Class && TypeStore.IsArrayLikeForView(type) && Session.Universe.Extension.AskHasOwnedFields(owner) && !_ctx.Classes.Any(c => TypeStore.DerivesFrom(c, owner)))
        {
            type = Store.ReadonlyView(type);
        }

        return type;
    }

    private void CheckAccess(MemberSymbol m, Node at, string name)
    {
        if (m.Owner is null)
        {
            return;
        }

        if (m.IsPrivateName || m.Access == AccessLevel.Private)
        {
            if (!_ctx.Classes.Any(c => ReferenceEquals(c.Declaration, m.Owner.Declaration)))
            {
                if (m.IsPrivateName)
                {
                    Err("TS18013", $"Property '{name}' is not accessible outside class '{m.Owner.Declaration.Name}' because it has a private identifier.", at);
                }
                else
                {
                    Err("TS2341", $"Property '{name}' is private and only accessible within class '{m.Owner.Declaration.Name}'.", at);
                }
            }
        }
        else if (m.Access == AccessLevel.Protected)
        {
            if (!_ctx.Classes.Any(c => TypeStore.DerivesFrom(c, m.Owner)))
            {
                Err("TS2445", $"Property '{name}' is protected and only accessible within class '{m.Owner.Declaration.Name}' and its subclasses.", at);
            }
        }
    }

    private void ReportMissingProperty(TypeSymbol ot, string name, Node at)
    {
        if (ot.Kind == TypeKind.Never)
        {
            Err("TS2339", $"Property '{name}' does not exist on type 'never'.", at);
            return;
        }

        string? best = null;
        int bestD = 99;
        var pool = ot.Kind is TypeKind.Union or TypeKind.Intersection ? ot.Types.SelectMany(t => Store.AllMembersOf(t).Keys).Distinct() : Store.AllMembersOf(ot).Keys;
        foreach (var k in pool)
        {
            if (k == name || k.StartsWith("@@", StringComparison.Ordinal))
            {
                continue;
            }

            int d = Edit(name, k);
            if (name.Length >= 3 && d < bestD && d <= Math.Max(1, name.Length * 2 / 5))
            {
                bestD = d;
                best = k;
            }
        }

        string pt = ot.ToString();
        if (ot.IsStaticSide && ot.InstanceType is { Kind: TypeKind.Class })
        {
            pt = "typeof " + ot.InstanceType.Declaration.Name;
        }

        if (best is not null)
        {
            Err("TS2551", $"Property '{name}' does not exist on type '{pt}'. Did you mean '{best}'?", at);
        }
        else
        {
            Err("TS2339", $"Property '{name}' does not exist on type '{pt}'.", at);
        }
    }

    private TypeSymbol CheckSuperMember(MemberExpression m)
    {
        var sup = _ctx.SuperInstance;
        if (sup is null)
        {
            Err("TS17011", "'super' must be called before accessing a property of 'super' in the constructor of a derived class.", m);
            Err("TS2335", "'super' can only be referenced in a derived class.", m.Object);
            return Store.Error;
        }

        string name = MemberName(m.Property);
        var member = Store.FindProperty(sup, name);
        if (member is null)
        {
            ReportMissingProperty(sup, name, m.Property);
            return Store.Error;
        }

        _memberOf[m] = member;
        CheckAccess(member, m.Property, name);
        if (RefKey(m) is { } key && _ctx.Flow.Narrowed.TryGetValue(key, out var narrowed))
        {
            return narrowed;
        }

        return member.IsOptional ? Store.Union(member.Type, Store.Undefined) : member.Type;
    }

    private TypeSymbol CheckElementAccess(ElementAccessExpression ea)
    {
        var ot0 = CheckExpr(ea.Object, null);
        bool sc = _shortCircuited.Contains(ea.Object);
        var idx = CheckExpr(ea.Index, null);
        var ot = PrepareReceiver(ea.Object, ot0, ea.IsOptional, ref sc);
        if (ot is null)
        {
            return Store.Error;
        }

        TypeSymbol result = ElementType(ot, idx, ea);
        if (RefKey(ea) is { } key && _ctx.Flow.Narrowed.TryGetValue(key, out var narrowed))
        {
            result = narrowed;
        }

        if (sc)
        {
            _shortCircuited.Add(ea);
            result = Store.Union(result, Store.Undefined);
        }

        return result;
    }

    private TypeSymbol ElementType(TypeSymbol ot, TypeSymbol idx, ElementAccessExpression ea)
    {
        if (ot.Kind == TypeKind.Any || ot.IsError)
        {
            return ot;
        }

        if (idx.IsError)
        {
            return Store.Error;
        }

        // a table written where it is read, `({ a: 1, b: 2 })[key]`, gives one of its values or nothing
        if (idx.Kind is TypeKind.String or TypeKind.Number && Unparen(ea.Object) is ObjectLiteral && ot.Kind == TypeKind.Object && ot.StringIndex is null && ot.NumberIndex is null)
        {
            return Store.Union(Store.AllMembersOf(ot).Values.Select(m => m.Type).Append(Store.Undefined));
        }

        if (ea.Index is MemberExpression { Object: Identifier { Name: "Symbol" } } or Identifier && ConstantKeyName(ea.Index) is { } symbol && symbol.StartsWith("@@", StringComparison.Ordinal))
        {
            var p = Store.FindProperty(ot, symbol);

            // a type parameter or an index signature may still hold it: those are typed as any other key
            bool open = ot.Kind == TypeKind.TypeParameter || Store.Apparent(ot)?.StringIndex is not null;
            if (p is null && !open)
            {
                Err("TS7053", $"Element implicitly has an 'any' type because expression of type 'symbol' can't be used to index type '{ot}'.", ea);
                return Store.Error;
            }

            if (p is not null || !open)
            {
                return p?.Type ?? ot;
            }
        }

        var parts = new List<TypeSymbol>();
        foreach (var o in Store.Constituents(ot))
        {
            foreach (var i in Store.Constituents(idx))
            {
                parts.Add(ElementOf(o, i, ea, ot, idx));
            }
        }

        return Store.Union(parts);
    }

    // whether `x["name"]` goes by the rules of `x.name` because of the symbol provider
    private bool IsMemberKey(TypeSymbol receiver, string name)
    {
        if (Session.Symbols is not { } symbols || receiver.Kind is not (TypeKind.Class or TypeKind.Interface))
        {
            return false;
        }

        var declared = Store.FindProperty(receiver, name);
        return symbols.ResolveMember(receiver, name, declared) is not null
            || (symbols.TreatsKeysAsMembers(receiver) && (declared is not null || Store.Apparent(receiver)?.StringIndex is null));
    }

    private TypeSymbol ElementOf(TypeSymbol o, TypeSymbol i, ElementAccessExpression ea, TypeSymbol wholeObject, TypeSymbol wholeIndex)
    {
        if (o.IsError || i.IsError || o.Kind == TypeKind.Any)
        {
            return o.Kind == TypeKind.Any ? o : Store.Error;
        }

        if (i.Kind == TypeKind.Any)
        {
            return Store.Any;
        }

        // a branded string or number indexes like the plain one
        if (i.Kind == TypeKind.Intersection && !i.IsGeneric && i.Types.FirstOrDefault(x => x.IsLiteral || x.Kind is TypeKind.String or TypeKind.Number or TypeKind.TemplateLiteral) is { } basic)
        {
            i = basic;
        }

        if (i.Kind == TypeKind.StringLiteral && IsMemberKey(o, (string)i.Value!))
        {
            return PropertyOf(o, (string)i.Value!, ea.Index, ea, write: false);
        }

        if (o.Kind == TypeKind.Tuple && i.Kind == TypeKind.NumberLiteral)
        {
            double d = (double)i.Value!;
            if (d >= 0 && d < o.Types.Count && d == Math.Floor(d))
            {
                var e = o.Types[(int)d];
                return o.TupleElements[(int)d].IsOptional ? Store.Union(e, Store.Undefined) : e;
            }

            if (!o.TupleElements.Any(x => x.IsRest))
            {
                Err("TS2493", $"Tuple type '{o}' of length '{o.Types.Count}' has no element at index '{d}'.", ea.Index);
                return Store.Error;
            }
        }

        // an enum indexes as the values it holds do
        if (i.Kind == TypeKind.EnumMember && i.Value is string text)
        {
            i = Store.Literal(text);
        }
        else if (i.Kind == TypeKind.EnumMember && i.Value is double value && Store.FindProperty(o, NumberText.Of(value)) is not null)
        {
            i = Store.Literal(value);
        }
        else if (i.Kind == TypeKind.Enum && i.Types.Count > 0 && EnumKeyedProperties(o, i) is { } keyed)
        {
            return keyed;
        }
        else if (i.Kind == TypeKind.Enum && i.Types.Count > 0 && i.Types.All(m => m.Value is double))
        {
            i = Store.Number;
        }

        if (i.Kind is TypeKind.StringLiteral)
        {
            string name = (string)i.Value!;
            var p = Store.FindProperty(o, name);
            if (p is null)
            {
                Err("TS7053", $"Element implicitly has an 'any' type because expression of type '{i}' can't be used to index type '{o}'.\n  Property '{name}' does not exist on type '{o}'.", ea);
                return Store.Error;
            }

            _memberOf[ea] = p;
            CheckAccess(p, ea.Index, name);
            var t = Store.MemberTypeFor(p, o);
            return p.IsOptional ? Store.Union(t, Store.Undefined) : t;
        }

        if (i.IsGeneric || o.IsGeneric && o.Kind is TypeKind.TypeParameter)
        {
            var key = Store.KeyOf(o);
            if (!Store.IsAssignable(i, key) && !(o.Kind == TypeKind.TypeParameter && o.Constraint is { } oc && Store.IsAssignable(i, Store.KeyOf(oc))))
            {
                Err("TS2536", $"Type '{i}' cannot be used to index type '{o}'.", ea.Index);
                return Store.Error;
            }

            return Store.IndexedAccess(o, i);
        }

        var ap = Store.Apparent(o);
        if (ap is null)
        {
            Err("TS2538", $"Type '{i}' cannot be used as an index type.", ea.Index);
            return Store.Error;
        }

        if (i.Kind is TypeKind.Number or TypeKind.NumberLiteral || (i.Kind == TypeKind.EnumMember && i.Value is double) || (i.Kind == TypeKind.Enum && IsNumberLike(i)))
        {
            if (TypeStore.IsArrayReference(ap))
            {
                return ap.TypeArguments[0];
            }

            // an interface that extends Array<T> (RegExpExecArray) indexes like the array
            if (ArrayElementViaBases(ap) is { } viaBase)
            {
                return viaBase;
            }

            if (o.Kind == TypeKind.Tuple)
            {
                return Store.Union(o.Types);
            }

            if (ap.NumberIndex is { } ni)
            {
                return ni.ValueType;
            }

            if (ap.StringIndex is { } si)
            {
                return si.ValueType;
            }

            if (o.Kind is TypeKind.String or TypeKind.StringLiteral)
            {
                return Store.String;
            }

            if (i.Kind == TypeKind.NumberLiteral && Store.FindProperty(o, NumberText.Of((double)i.Value!)) is { } np)
            {
                return np.Type;
            }
        }
        else if (i.Kind is TypeKind.String or TypeKind.TemplateLiteral)
        {
            if (ap.StringIndex is { } si)
            {
                return si.ValueType;
            }
        }
        else if (!(i.Kind is TypeKind.Symbol))
        {
            Err("TS2538", $"Type '{i}' cannot be used as an index type.", ea.Index);
            return Store.Error;
        }

        // index signatures of an intersection's members
        if (ap.Kind == TypeKind.Intersection && i.Kind is TypeKind.String or TypeKind.Number or TypeKind.TemplateLiteral
            && Store.IndexedAccess(ap, i.Kind == TypeKind.Number ? Store.Number : Store.String) is { Kind: not TypeKind.IndexedAccess } found)
        {
            return found;
        }

        Err("TS7053", $"Element implicitly has an 'any' type because expression of type '{Store.Widen(wholeIndex)}' can't be used to index type '{wholeObject}'.\n  No index signature with a parameter of type '{(i.Kind is TypeKind.Number or TypeKind.NumberLiteral ? "number" : "string")}' was found on type '{o}'.", ea);
        return Store.Error;
    }

    // ---------- calls ----------

    private sealed class ArgInfo
    {
        public Expression Node { get; init; } = null!;

        public TypeSymbol? Pre { get; init; }

        public bool IsSpreadRest { get; init; }

        public bool ContextSensitive { get; init; }
    }

    private static bool IsContextSensitive(Expression e, int depth = 0)
    {
        DeepSource.Check();
        switch (e)
        {
            case ArrowFunction af: return af.Parameters.Any(p => p.Type is null) || (af.Body is Expression be && depth < 3 && IsContextSensitive(be, depth + 1));
            case FunctionExpression fe: return fe.Parameters.Any(p => p.Type is null);
            case ParenthesizedExpression p: return IsContextSensitive(p.Expression, depth);
            case ObjectLiteral ol when depth < 3:
                return ol.Properties.Any(p => p switch
                {
                    PropertyAssignment pa => IsContextSensitive(pa.Value, depth + 1),
                    MethodDeclaration md => md.Parameters.Any(x => x.Type is null),
                    _ => false,
                });
            case ArrayLiteral al when depth < 3:
                return al.Elements.Any(x => x is not null && IsContextSensitive(x, depth + 1));
            case ConditionalExpression ce: return IsContextSensitive(ce.Consequent, depth + 1) || IsContextSensitive(ce.Alternate, depth + 1);
        }

        return false;
    }

    private TypeSymbol CheckCall(CallExpression c, TypeSymbol? ctxType)
    {
        if (c.Callee is SuperExpression)
        {
            return CheckSuperCall(c);
        }

        var calleeType = CheckExpr(c.Callee, null);
        bool sc = _shortCircuited.Contains(c.Callee);
        if (c.IsOptional)
        {
            sc = true;
            calleeType = RemoveNullish(calleeType);
            if (calleeType.Kind == TypeKind.Union)
            {
                calleeType = Store.Union(Store.Constituents(calleeType).Where(x => x.Kind != TypeKind.Void));
            }
        }
        else if (sc)
        {
            calleeType = RemoveUndefinedOnly(calleeType);
        }
        else if (HasNullish(calleeType) && calleeType.Kind != TypeKind.Any)
        {
            Err("TS2722", $"Cannot invoke an object which is possibly '{(Store.Constituents(calleeType).Any(x => x.Kind == TypeKind.Null) ? "null" : "undefined")}'.", c.Callee);
            calleeType = RemoveNullish(calleeType);
        }

        TypeSymbol result;
        if (calleeType.Kind == TypeKind.Any || calleeType.IsError)
        {
            foreach (var a in c.Arguments)
            {
                CheckExpr(a is SpreadElement sp ? sp.Expression : a, null);
            }

            result = calleeType;
        }
        else
        {
            var sigs = CallSignaturesOf(calleeType, c.Callee, isNew: false);
            result = sigs is null
                ? CheckArgsOnly(c.Arguments)
                : ResolveCall(sigs, c.Arguments, c, calleeType, ctxType, c.TypeArguments);
        }

        if (c.Callee is MemberExpression { Property: Identifier { Name: "push" or "unshift" } } grow)
        {
            GrowEvolvingArray(grow.Object, c.Arguments.Select(SpeculatedElementType));
        }

        if (sc)
        {
            _shortCircuited.Add(c);
            result = Store.Union(result, Store.Undefined);
        }

        return result;
    }

    private TypeSymbol SpeculatedElementType(Expression argument)
    {
        if (argument is not SpreadElement spread)
        {
            return Speculate(() => CheckExpr(argument, null));
        }

        var t = Speculate(() => CheckExpr(spread.Expression, null));
        return t.ArrayElementType ?? Store.IterationElementType(t) ?? Store.Any;
    }

    private TypeSymbol CheckArgsOnly(IReadOnlyList<Expression> args)
    {
        foreach (var a in args)
        {
            CheckExpr(a is SpreadElement sp ? sp.Expression : a, null);
        }

        return Store.Error;
    }

    private TypeSymbol CheckSuperCall(CallExpression c)
    {
        var sup = _ctx.SuperStatic;
        if (sup is null || _ctx.Fn is not { IsConstructor: true })
        {
            Err("TS2337", "Super calls are not permitted outside constructors or in nested functions inside constructors.", c);
            return CheckArgsOnly(c.Arguments);
        }

        var sigs = CallSignaturesOf(sup, c.Callee, isNew: true);
        if (sigs is null)
        {
            return CheckArgsOnly(c.Arguments);
        }

        ResolveCall(sigs, c.Arguments, c, sup, null, c.TypeArguments, superBase: _ctx.SuperInstance);
        return Store.Void;
    }

    /// <summary><c>f&lt;T&gt;</c>: the value with its generic signatures filled in, for those that take this many type arguments.</summary>
    private TypeSymbol CheckInstantiation(InstantiationExpression ie)
    {
        var type = CheckExpr(ie.Expression, null);
        var written = ie.TypeArguments.Select(ResolveType).ToList();
        if (type.Kind == TypeKind.Any || type.IsError)
        {
            return type;
        }

        // each member of a union is filled in by itself; one that has nothing to fill stays as it is
        bool applied = false;
        var result = Store.Union(Store.Constituents(type).Select(Instantiated).ToList());
        if (!applied)
        {
            Err("TS2635", $"Type '{type}' has no signatures for which the type argument list is applicable.", ie);
            return Store.Error;
        }

        return result;

        TypeSymbol Instantiated(TypeSymbol member)
        {
            var shape = member is { Kind: TypeKind.TypeParameter, Constraint: { } c } ? c : member;
            var parts = shape.Kind == TypeKind.Intersection ? shape.Types : [shape];
            var calls = Filled(parts.SelectMany(p => p.CallSignatures).ToList());
            var constructs = Filled(parts.SelectMany(p => p.ConstructSignatures).ToList());
            if (calls.Count == 0 && constructs.Count == 0)
            {
                return member;
            }

            applied = true;
            return Store.NewObject(Store.AllMembersOf(shape).Values.ToList(), calls, constructs, shape.StringIndex, shape.NumberIndex, _ctx.Scope.TypeParamsInScope);
        }

        List<SignatureSymbol> Filled(IReadOnlyList<SignatureSymbol> signatures)
        {
            var filled = new List<SignatureSymbol>();
            foreach (var sig in signatures)
            {
                var parameters = sig.TypeParameters;
                if (written.Count > parameters.Count || written.Count < parameters.Count(p => p.Default is null))
                {
                    continue;
                }

                var all = new List<TypeSymbol>(written);
                for (int i = written.Count; i < parameters.Count; i++)
                {
                    all.Add(parameters[i].Default is { } d ? Store.Substitute(d, new TypeMapper(parameters.Take(i).ToList(), all.ToList())) : Store.Unknown);
                }

                var mapper = new TypeMapper(parameters, all);
                for (int i = 0; i < written.Count; i++)
                {
                    if (parameters[i].Constraint is { } bound && Store.Substitute(bound, mapper) is var cs && !written[i].IsError && !Store.IsAssignable(written[i], cs))
                    {
                        Err("TS2344", $"Type '{written[i]}' does not satisfy the constraint '{cs}'.", ie.TypeArguments[i]);
                    }
                }

                var s = Store.SubstituteSignature(sig, mapper);
                s.TypeParameters = [];
                filled.Add(s);
            }

            return filled;
        }
    }

    private TypeSymbol CheckNew(NewExpression n, TypeSymbol? ctxType)
    {
        var calleeType = CheckExpr(n.Callee, null);
        if (calleeType.Kind == TypeKind.Any || calleeType.IsError)
        {
            CheckArgsOnly(n.Arguments);
            return calleeType;
        }

        if (HasNullish(calleeType))
        {
            Err("TS2722", "Cannot invoke an object which is possibly 'undefined'.", n.Callee);
            calleeType = RemoveNullish(calleeType);
        }

        if (calleeType.IsStaticSide && calleeType.InstanceType is { Kind: TypeKind.Class } inst)
        {
            if (inst.Declaration.IsAbstract)
            {
                Err("TS2511", "Cannot create an instance of an abstract class.", n);
            }

            var access = calleeType.ConstructorAccess;
            if (access == AccessLevel.Private && !_ctx.Classes.Any(cl => ReferenceEquals(cl.Declaration, inst.Declaration)))
            {
                Err("TS2673", $"Constructor of class '{inst.Declaration.Name}' is private and only accessible within the class declaration.", n);
            }
            else if (access == AccessLevel.Protected && !_ctx.Classes.Any(cl => TypeStore.DerivesFrom(cl, inst.Declaration)))
            {
                Err("TS2674", $"Constructor of class '{inst.Declaration.Name}' is protected and only accessible within the class declaration.", n);
            }
        }

        var sigs = CallSignaturesOf(calleeType, n.Callee, isNew: true);
        if (sigs is null)
        {
            return CheckArgsOnly(n.Arguments);
        }

        return ResolveCall(sigs, n.Arguments, n, calleeType, ctxType, n.TypeArguments);
    }

    /// <summary>Constructing a mixin applied to a class takes the class's arguments and gives both instance types.</summary>
    private List<SignatureSymbol>? MixinSignatures(TypeSymbol t)
    {
        var mixin = t.Types.FirstOrDefault(x => x.InstanceType?.Declaration.MixinBase is not null && x.ConstructSignatures.Count > 0);
        if (mixin is null)
        {
            return null;
        }

        var added = mixin.ConstructSignatures[0].ReturnType;
        var result = t.Types.Where(x => !ReferenceEquals(x, mixin)).SelectMany(x => x.ConstructSignatures).Select(s =>
        {
            var mixed = new SignatureSymbol { TypeParameters = s.TypeParameters, Parameters = s.Parameters, Span = s.Span };
            mixed.Defer(Session.Universe, () => Store.Intersection(s.ReturnType, added));
            return mixed;
        }).ToList();
        return result.Count == 0 ? null : result;
    }

    private IReadOnlyList<SignatureSymbol>? CallSignaturesOf(TypeSymbol t, Node at, bool isNew)
    {
        var parts = Store.Constituents(t);
        // a value typed `Function` can be called, without any checking of the arguments
        var function = Store.GlobalType("Function");
        if (!isNew && function is not null && parts.Contains(function) && parts.All(p => ReferenceEquals(p, function) || p.CallSignatures.Count > 0))
        {
            return null;
        }

        var lists = new List<IReadOnlyList<SignatureSymbol>>();
        foreach (var p in parts)
        {
            // what `instanceof Function` leaves of a type parameter beside real functions says nothing more about the call
            if (!isNew && function is not null && parts.Count > 1 && p.Kind == TypeKind.Intersection && p.Types.Contains(function)
                && p.Types.All(x => x.CallSignatures.Count == 0 || ReferenceEquals(x, function)) && p.Types.Any(x => x.Kind == TypeKind.TypeParameter)
                && parts.Any(x => x.CallSignatures.Count > 0))
            {
                continue;
            }

            var ap = p.Kind == TypeKind.TypeParameter ? (p.Constraint ?? Store.Unknown) : p;
            var target = Store.Apparent(ap) is { } a && ap.Kind is not (TypeKind.Object or TypeKind.Interface or TypeKind.Class) ? a : ap;
            var sigs = isNew ? target.ConstructSignatures : target.CallSignatures;
            if (isNew && target.Kind == TypeKind.Intersection && MixinSignatures(target) is { } mixed)
            {
                sigs = mixed;
            }

            if (sigs.Count == 0 && target.Kind == TypeKind.Intersection)
            {
                sigs = target.Types.SelectMany(x => isNew ? x.ConstructSignatures : x.CallSignatures).ToList();
            }

            if (sigs.Count == 0)
            {
                if (isNew && target.CallSignatures.Count > 0)
                {
                    Err("TS7009", "'new' expression, whose target lacks a construct signature, implicitly has an 'any' type.", at);
                }
                else if (isNew)
                {
                    Err("TS2351", $"This expression is not constructable.\n  Type '{t}' has no construct signatures.", at);
                }
                else if (p.IsStaticSide && p.InstanceType is { Kind: TypeKind.Class })
                {
                    Err("TS2348", $"Value of type '{p}' is not callable. Did you mean to include 'new'?", at);
                }
                else
                {
                    Err("TS2349", $"This expression is not callable.\n  Type '{t}' has no call signatures.", at);
                }

                return null;
            }

            lists.Add(sigs);
        }

        if (lists.Count == 1)
        {
            return lists[0];
        }

        if (lists.All(l => l.Count == 1))
        {
            var first = lists[0][0];
            if (lists.All(l => l[0].Parameters.Count == first.Parameters.Count && l[0].TypeParameters.Count == 0))
            {
                var ps = new List<ParameterSymbol>();
                for (int i = 0; i < first.Parameters.Count; i++)
                {
                    var pt = Store.Intersection(lists.Select(l => l[0].Parameters[i].Type));
                    ps.Add(new ParameterSymbol(first.Parameters[i].Name, pt, lists.Any(l => l[0].Parameters[i].IsOptional), first.Parameters[i].IsRest));
                }

                var u = new SignatureSymbol { Parameters = ps, Span = first.Span };
                u.ReturnType = Store.Union(lists.Select(l => l[0].ReturnType));
                return [u];
            }
        }

        Err("TS2349", $"This expression is not callable. Each member of the union type '{t}' has signatures, but none of those signatures are compatible with each other.", at);
        return null;
    }

    private List<ArgInfo> BuildArgs(IReadOnlyList<Expression> args)
    {
        var list = new List<ArgInfo>();
        foreach (var a in args)
        {
            if (a is SpreadElement sp)
            {
                var st = CheckExpr(sp.Expression, null);
                if (st.Kind == TypeKind.Tuple)
                {
                    foreach (var t in st.Types)
                    {
                        list.Add(new ArgInfo { Node = sp.Expression, Pre = t });
                    }
                }
                else
                {
                    var el = st.Kind == TypeKind.Any ? st : st.Kind == TypeKind.TypeParameter && TypeStore.IsRestType(st) ? Store.IndexedAccess(st, Store.Number) : Store.IterationElementType(st);
                    if (el is null)
                    {
                        Err("TS2488", $"Type '{st}' must have a '[Symbol.iterator]()' method that returns an iterator.", sp.Expression);
                        el = Store.Error;
                    }

                    list.Add(new ArgInfo { Node = sp.Expression, Pre = el, IsSpreadRest = true });
                }
            }
            else
            {
                list.Add(new ArgInfo { Node = a, ContextSensitive = IsContextSensitive(a) });
            }
        }

        return list;
    }

    /// <summary>An argument for a parameter whose type is, or holds, a <c>const</c> type parameter keeps its literals.</summary>
    private TypeSymbol CheckArgument(Expression argument, TypeSymbol expected, TypeSymbol declared) =>
        Unparen(argument) is ArrayLiteral or ObjectLiteral or LiteralExpression && NamesConstParameter(declared)
            ? ConstArgument(argument, expected, declared)
            : CheckExpr(argument, expected);

    /// <summary>
    /// <c>as const</c> makes an array readonly; an argument stays writable where the parameter says so: an array or tuple written around the
    /// type parameter, or a constraint that asks for a writable array. A constraint the constant reading cannot meet leaves the plain one.
    /// </summary>
    private TypeSymbol ConstArgument(Expression argument, TypeSymbol expected, TypeSymbol declared)
    {
        var type = Run(_ctx with { InConstContext = true }, () => CheckExpr(argument, expected));
        var parameter = declared.IsConstParameter ? declared
            : TypeStore.IsArrayReference(declared) ? declared.TypeArguments[0]
            : declared.Kind == TypeKind.Tuple ? declared.Types.First(e => e.IsConstParameter)
            : declared;
        var bound = parameter.Constraint;
        bool writable = declared.IsConstParameter
            ? bound is not null && Store.Constituents(bound).Any(TypeStore.IsArrayLikeForView)
            : !declared.IsReadonlyTuple && !TypeStore.IsReadonlyArrayReference(declared);
        if (writable && type.IsReadonlyTuple)
        {
            type = Store.Tuple(type.Types, type.TupleElements, false);
        }

        if (bound is null || Unparen(argument) is not (ArrayLiteral or ObjectLiteral))
        {
            return type;
        }

        // one of the arguments gathered into a rest parameter is held to the bound's element
        bool fits = Store.IsAssignable(type, Store.Substitute(declared, new TypeMapper([parameter], [bound])))
            || bound.ArrayElementType is { } element && Store.IsAssignable(type, element);
        return fits ? type : CheckExpr(argument, expected);
    }

    private static bool NamesConstParameter(TypeSymbol t) =>
        t.IsConstParameter
        || t.Kind == TypeKind.Tuple && t.Types.Any(e => e.IsConstParameter)
        || TypeStore.IsArrayReference(t) && t.TypeArguments[0].IsConstParameter;

    private bool ArityOk(SignatureSymbol sig, List<ArgInfo> args)
    {
        sig = Store.ExpandRest(sig);
        int n = args.Count;
        bool spread = args.Any(a => a.IsSpreadRest);
        if (!sig.HasRest && n > sig.Parameters.Count && !(spread && n - 1 <= sig.Parameters.Count))
        {
            return false;
        }

        return spread ? true : n >= sig.MinArgs;
    }

    private TypeSymbol ResolveCall(IReadOnlyList<SignatureSymbol> sigs, IReadOnlyList<Expression> argNodes, Node call, TypeSymbol calleeType, TypeSymbol? ctxType, IReadOnlyList<TypeNode> typeArgNodes, List<TypeSymbol?>? precheckedArgs = null, TypeSymbol? superBase = null)
    {
        var args = BuildArgs(argNodes);
        if (precheckedArgs is not null)
        {
            args = argNodes.Select((a, i) => new ArgInfo { Node = a, Pre = precheckedArgs[i] }).ToList();
        }

        var explicitArgs = typeArgNodes.Count > 0 ? typeArgNodes.Select(ResolveType).ToList() : null;
        if (explicitArgs is not null)
        {
            var withTps = sigs.Where(s => s.TypeParameters.Count >= explicitArgs.Count && s.TypeParameters.Count(tp => tp.Default is null) <= explicitArgs.Count).ToList();
            if (withTps.Count > 0)
            {
                sigs = withTps;
            }
        }
        SignatureSymbol? chosen = null;
        if (sigs.Count == 1)
        {
            chosen = sigs[0];
            if (!ArityOk(chosen, args))
            {
                ReportArity(chosen, args, call);
                CheckArgsLoose(args);
                return Store.Error;
            }
        }
        else
        {
            var candidates = sigs.Where(s => ArityOk(s, args)).ToList();
            foreach (var cand in candidates)
            {
                bool ok = Speculate(() => ApplyCandidate(cand, args, explicitArgs, ctxType, call, report: false, out _));
                if (ok)
                {
                    chosen = cand;
                    break;
                }
            }

            if (chosen is null)
            {
                if (candidates.Count == 0)
                {
                    var counts = sigs.Select(s => s.HasRest ? int.MaxValue : s.Parameters.Count).ToList();
                    Err("TS2575", $"No overload expects {args.Count} arguments, but overloads do exist that expect either {string.Join(" or ", sigs.Select(s => s.MinArgs == s.Parameters.Count ? s.Parameters.Count.ToString() : $"{s.MinArgs}-{s.Parameters.Count}").Distinct())} arguments.", call);
                }
                else
                {
                    // report against the last candidate for a precise message, wrapped as TS2769
                    var last = candidates[^1];
                    var saved = _diags.Count;
                    ApplyCandidate(last, args, explicitArgs, ctxType, call, report: true, out _);
                    string detail = _diags.Count > saved ? _diags[saved].Message : "";
                    if (_diags.Count > saved)
                    {
                        _diags.RemoveRange(saved, _diags.Count - saved);
                    }

                    Err("TS2769", "No overload matches this call." + (detail.Length > 0 ? "\n  " + detail.Replace("\n", "\n  ", StringComparison.Ordinal) : ""), call);
                }

                CheckArgsLoose(args);
                return Store.Error;
            }
        }

        ApplyCandidate(chosen, args, explicitArgs, ctxType, call, report: true, out var result);
        if (superBase is not null)
        {
            return Store.Void;
        }

        return result;
    }

    private static bool IsTupleOrArrayOfTuple(TypeSymbol t) => t.Kind == TypeKind.Tuple || TypeStore.IsArrayReference(t) && t.TypeArguments[0].Kind == TypeKind.Tuple;

    private void CheckArgsLoose(List<ArgInfo> args)
    {
        foreach (var a in args)
        {
            if (a.Pre is null)
            {
                CheckExpr(a.Node, null);
            }
        }
    }

    private void ReportArity(SignatureSymbol sig, List<ArgInfo> args, Node call)
    {
        sig = Store.ExpandRest(sig);
        int min = sig.MinArgs;
        int max = sig.HasRest ? int.MaxValue : sig.Parameters.Count;
        string expected = max == int.MaxValue ? $"at least {min}" : (min == max ? min.ToString() : $"{min}-{max}");
        if (args.Count > max)
        {
            Err("TS2554", $"Expected {expected} arguments, but got {args.Count}.", args[max].Node);
        }
        else
        {
            Err("TS2554", $"Expected {expected} arguments, but got {args.Count}.", call);
        }
    }

    /// <summary>Checks the arguments against one signature, inferring type parameters; true when every argument is assignable.</summary>
    private bool ApplyCandidate(SignatureSymbol sig, List<ArgInfo> args, List<TypeSymbol>? explicitArgs, TypeSymbol? ctxType, Node call, bool report, out TypeSymbol result)
    {
        var s = sig;
        var types = new TypeSymbol?[args.Count];
        if (sig.TypeParameters.Count > 0)
        {
            if (explicitArgs is not null)
            {
                int required = sig.TypeParameters.Count(tp => tp.Default is null);
                if (explicitArgs.Count < required || explicitArgs.Count > sig.TypeParameters.Count)
                {
                    if (report)
                    {
                        Err("TS2558", $"Expected {(required == sig.TypeParameters.Count ? required.ToString() : $"{required}-{sig.TypeParameters.Count}")} type arguments, but got {explicitArgs.Count}.", call);
                    }

                    result = Store.Error;
                    return false;
                }

                var all = new List<TypeSymbol>(explicitArgs);
                for (int i = explicitArgs.Count; i < sig.TypeParameters.Count; i++)
                {
                    all.Add(sig.TypeParameters[i].Default is { } d ? Store.Substitute(d, new TypeMapper(sig.TypeParameters.Take(i).ToList(), all.ToList())) : Store.Unknown);
                }

                for (int i = 0; i < sig.TypeParameters.Count; i++)
                {
                    if (sig.TypeParameters[i].Constraint is { } cons)
                    {
                        var cs = Store.Substitute(cons, new TypeMapper(sig.TypeParameters, all));
                        if (!all[i].IsError && !Store.IsAssignable(all[i], cs))
                        {
                            if (report)
                            {
                                Err("TS2344", $"Type '{all[i]}' does not satisfy the constraint '{cs}'.", call);
                            }

                            result = Store.Error;
                            return false;
                        }
                    }
                }

                s = Store.SubstituteSignature(sig, new TypeMapper(sig.TypeParameters, all));
                s.TypeParameters = [];
            }
            else
            {
                var ictx = new InferenceContext(sig.TypeParameters);
                if (ctxType is not null && (!ctxType.IsGeneric || IsTupleOrArrayOfTuple(ctxType)))
                {
                    // A wrapper such as `U[]` is matched against each member of an expected union, so that `A[] | Iterable<A> | null` still says what `U` is.
                    bool perMember = ctxType.Kind == TypeKind.Union && sig.ReturnType.Kind != TypeKind.TypeParameter;
                    foreach (var expected in perMember ? ctxType.Types.Where(t => t.Kind is not (TypeKind.Null or TypeKind.Undefined)) : [ctxType])
                    {
                        Store.InferFrom(expected, sig.ReturnType, ictx, contra: false);
                    }

                    // a function type expected of the result says what its parameters are, which is a hint like any other
                    for (int i = 0; i < ictx.Candidates.Length; i++)
                    {
                        ictx.ReturnCands[i].AddRange(ictx.Candidates[i]);
                        ictx.ReturnCands[i].AddRange(ictx.Contra[i]);
                        ictx.Candidates[i].Clear();
                        ictx.Contra[i].Clear();
                    }
                }

                // `...args: T` takes the remaining arguments together, as a tuple
                int gathered = TypeStore.GenericRestIndex(sig);
                if (gathered >= 0 && args.Count >= gathered && !args.Skip(gathered).Any(a => a.ContextSensitive))
                {
                    var restType = sig.Parameters[^1].Type;
                    var rest = args.Skip(gathered).ToList();
                    if (rest is [{ IsSpreadRest: true, Pre: { Kind: TypeKind.IndexedAccess, Operand: { } whole } }])
                    {
                        Store.InferFrom(whole, restType, ictx);
                    }
                    else if (!rest.Any(a => a.IsSpreadRest))
                    {
                        var elements = new List<TypeSymbol>();
                        for (int i = gathered; i < args.Count; i++)
                        {
                            var t = args[i].Pre ?? CheckArgument(args[i].Node, Store.Substitute(Store.ParamTypeAt(sig, i)!, Store.PartialMapper(ictx)), restType);
                            types[i] = t;
                            elements.Add(Store.KeepsLiterals(restType) ? t : Store.Widen(t));
                        }

                        Store.InferFrom(Store.Tuple(elements), restType, ictx);
                    }
                }

                for (int i = 0; i < args.Count; i++)
                {
                    var a = args[i];
                    var p = Store.ParamTypeAt(sig, i);
                    if (types[i] is not null)
                    {
                        continue;
                    }

                    if (a.Pre is not null)
                    {
                        types[i] = a.Pre;
                        if (p is not null)
                        {
                            Store.InferFrom(a.Pre, p, ictx);
                        }

                        continue;
                    }

                    if (a.ContextSensitive || p is null)
                    {
                        continue;
                    }

                    // `[...T]` asks for a tuple, which the contextual type has to keep saying
                    var partial = p.Kind == TypeKind.Tuple && p.TupleElements.Any(e => e.IsVariadic) ? p : Store.Substitute(p, Store.PartialMapper(ictx));
                    var t = CheckArgument(a.Node, partial, p);
                    types[i] = t;
                    Store.InferFrom(t, p, ictx);
                }

                for (int i = 0; i < args.Count; i++)
                {
                    var a = args[i];
                    if (types[i] is not null || p0(i) is null)
                    {
                        continue;
                    }

                    var p = p0(i)!;
                    var mapper = Store.InferredMapper(ictx);
                    var pc = Store.Substitute(p, mapper);
                    var t = CheckArgument(a.Node, pc, p);
                    types[i] = t;
                    Store.InferFrom(t, p, ictx);
                }

                TypeSymbol? p0(int i) => Store.ParamTypeAt(sig, i);
                var retTop = Store.TopLevelTypeParams(sig.ReturnType);
                var finalMapper = Store.InferredMapper(ictx, retTop);
                s = Store.SubstituteSignature(sig, finalMapper);
                s.TypeParameters = [];
            }
        }

        // a rest parameter that turned out to be a tuple has the tuple's arity
        var expanded = Store.ExpandRest(s);
        if (!ReferenceEquals(expanded, s) && !ArityOk(expanded, args))
        {
            if (report)
            {
                ReportArity(expanded, args, call);
            }

            result = s.ReturnType;
            return false;
        }

        bool ok = true;
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            var p = Store.ParamTypeAt(s, i);
            if (p is null)
            {
                if (types[i] is null && a.Pre is null)
                {
                    CheckExpr(a.Node, null);
                }

                continue;
            }

            var t = types[i] ?? a.Pre ?? CheckExpr(a.Node, p);
            if (t.IsError)
            {
                continue;
            }

            if (!Store.IsAssignable(t, p, out string? reason) || (t.IsFreshObject && !IsExcessFree(t, p)))
            {
                ok = false;
                if (report)
                {
                    if (Store.IsAssignable(t, p) && t.IsFreshObject)
                    {
                        ReportExcess(t, p);
                    }
                    else
                    {
                        string msg = $"Argument of type '{t}' is not assignable to parameter of type '{p}'.";
                        if (reason is not null && !reason.StartsWith("Type '", StringComparison.Ordinal))
                        {
                            msg += "\n  " + reason.Replace("\n", "\n  ", StringComparison.Ordinal);
                        }
                        else if (reason is not null && !reason.StartsWith($"Type '{t}' is not assignable to type '{p}'", StringComparison.Ordinal))
                        {
                            msg += "\n  " + reason.Replace("\n", "\n  ", StringComparison.Ordinal);
                        }

                        Err("TS2345", msg, a.Node);
                    }
                }
                else
                {
                    break;
                }
            }
        }

        result = ok ? s.ReturnType : Store.Error;
        if (!ok && report)
        {
            result = s.ReturnType;
        }

        return ok;
    }

    private bool IsExcessFree(TypeSymbol fresh, TypeSymbol target)
    {
        bool before = _speculative > 0;
        int errs = _specErrors;
        _speculative++;
        try
        {
            bool r = ReportExcess(fresh, target);
            return r && _specErrors == errs;
        }
        finally
        {
            _speculative--;
            _ = before;
        }
    }

    // `record[key]` where `record` has a property for every member of the key's enum
    private TypeSymbol? EnumKeyedProperties(TypeSymbol holder, TypeSymbol enumType)
    {
        var held = new List<TypeSymbol>();
        foreach (var member in enumType.Types)
        {
            var name = member.Value is double number ? NumberText.Of(number) : member.Value as string;
            if (name is null || Store.FindProperty(holder, name) is not { } property)
            {
                return null;
            }

            held.Add(Store.MemberTypeFor(property, holder));
        }

        return Store.Union(held);
    }

    private static TypeSymbol? ArrayElementViaBases(TypeSymbol t)
    {
        DeepSource.Check();
        foreach (var b in t.BaseTypes)
        {
            if (TypeStore.IsArrayReference(b))
            {
                return b.TypeArguments[0];
            }

            if (ArrayElementViaBases(b) is { } e)
            {
                return e;
            }
        }

        return null;
    }
}
