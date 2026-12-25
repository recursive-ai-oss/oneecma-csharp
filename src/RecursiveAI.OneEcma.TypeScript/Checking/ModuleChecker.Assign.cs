using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    // ---------- assignment ----------

    private TypeSymbol CheckAssignment(AssignmentExpression a)
    {
        string op = a.Operator;
        if (op == "=")
        {
            if (a.Left is ObjectLiteral or ArrayLiteral)
            {
                var rt0 = CheckExpr(a.Right, null);
                AssignPattern(a.Left, rt0, a.Right);
                return rt0;
            }

            var lt = TargetDeclaredType(a.Left);
            var rt = CheckExpr(a.Right, lt);
            CheckWriteTarget(a.Left, rt, a.Right);
            return rt;
        }

        var left = CheckExpr(a.Left, null);
        var right = CheckExpr(a.Right, op is "&&=" or "||=" or "??=" ? left : null);
        if (op is "&&=" or "||=" or "??=" && PreserveLit(left))
        {
            right = Store.Regular(right);
        }

        TypeSymbol result;
        switch (op)
        {
            case "&&=": result = Store.Union(FalsyPart(left), right); break;
            case "||=": result = Store.UnionReduced(TruthyPart(left), right); break;
            case "??=": result = Store.UnionReduced(RemoveNullish(left), right); break;
            default:
                {
                    string bop = op[..^1];
                    var fake = new BinaryExpression { Operator = bop, Left = a.Left, Right = a.Right, Span = a.Span };
                    result = BinaryResult(bop, left, right, fake);
                    break;
                }
        }

        CheckWriteTarget(a.Left, Store.Widen(result), a.Right);
        return result;
    }

    private TypeSymbol BinaryResult(string op, TypeSymbol left, TypeSymbol right, BinaryExpression b)
    {
        if (left.IsError || right.IsError)
        {
            return op == "+" ? Store.Error : Store.Number;
        }

        if (op == "+")
        {
            if (left.Kind == TypeKind.Any || right.Kind == TypeKind.Any)
            {
                return Store.Any;
            }

            if (IsStringLike(left) || IsStringLike(right))
            {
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

            Err("TS2365", $"Operator '+=' cannot be applied to types '{Store.Widen(left)}' and '{Store.Widen(right)}'.", b);
            return Store.Error;
        }

        if (IsNumberLike(left) && IsNumberLike(right))
        {
            return Store.Number;
        }

        if (IsBigIntLike(left) && IsBigIntLike(right))
        {
            return Store.BigInt;
        }

        Err("TS2365", $"Operator '{op}=' cannot be applied to types '{Store.Widen(left)}' and '{Store.Widen(right)}'.", b);
        return Store.Number;
    }

    /// <summary>Declared (un-narrowed) type of an assignment target, used as the contextual type of the right-hand side.</summary>
    private TypeSymbol? TargetDeclaredType(Expression target)
    {
        switch (Unparen(target))
        {
            case Identifier id:
                return CurrentScope.LookupValue(id.Name)?.GetValueType();
            case MemberExpression or ElementAccessExpression:
                {
                    var saved = _ctx;
                    _ctx = _ctx with { Flow = Flow.Empty() };
                    try
                    {
                        return Speculate(() => CheckExpr(target, null));
                    }
                    finally
                    {
                        _ctx = saved;
                    }
                }
        }

        return null;
    }

    private void AssignPattern(Expression pattern, TypeSymbol value, Node rhs)
    {
        DeepSource.Check();
        switch (pattern)
        {
            case ObjectLiteral ol:
                foreach (var p in ol.Properties)
                {
                    switch (p)
                    {
                        case PropertyAssignment pa:
                            {
                                string? name = PropertyKeyName(pa.Name);
                                TypeSymbol pt = Store.Error;
                                if (name is not null && IsDynamicName(name) && !value.IsError)
                                {
                                    pt = Store.Apparent(value)?.StringIndex?.ValueType ?? Store.Any;
                                }
                                else if (name is not null && !value.IsError && value.Kind != TypeKind.Any)
                                {
                                    var m = Store.FindProperty(value, name);
                                    if (m is null)
                                    {
                                        Err("TS2339", $"Property '{name}' does not exist on type '{value}'.", pa.Name);
                                    }
                                    else
                                    {
                                        pt = m.IsOptional ? Store.Union(m.Type, Store.Undefined) : m.Type;
                                    }
                                }
                                else if (value.Kind == TypeKind.Any)
                                {
                                    pt = value;
                                }

                                AssignElement(pa.Value, pt, rhs);
                                break;
                            }

                        case ShorthandProperty sh:
                            {
                                var m = value.IsError || value.Kind == TypeKind.Any ? null : Store.FindProperty(value, sh.Name.Name);
                                TypeSymbol pt = value.Kind == TypeKind.Any ? value : (m is null ? Store.Error : (m.IsOptional ? Store.Union(m.Type, Store.Undefined) : m.Type));
                                if (m is null && !value.IsError && value.Kind != TypeKind.Any)
                                {
                                    Err("TS2339", $"Property '{sh.Name.Name}' does not exist on type '{value}'.", sh.Name);
                                }

                                CheckWriteTarget(sh.Name, sh.Initializer is null ? pt : Store.Union(RemoveFromUnion(pt, x => x.Kind == TypeKind.Undefined), CheckExpr(sh.Initializer, pt)), rhs);
                                break;
                            }
                    }
                }

                break;
            case ArrayLiteral al:
                for (int i = 0; i < al.Elements.Count; i++)
                {
                    var el = al.Elements[i];
                    if (el is null)
                    {
                        continue;
                    }

                    bool absent = false;
                    var member = value.Kind == TypeKind.Union ? UnionElementType(value, i, el is SpreadElement, out absent) : null;
                    if (member is not null)
                    {
                        if (absent)
                        {
                            Err("TS2339", $"Property '{i}' does not exist on type '{value}'.", el);
                        }

                        AssignElement(el is SpreadElement s ? s.Expression : el, absent ? Store.Error : member, rhs);
                        continue;
                    }

                    if (el is SpreadElement sp)
                    {
                        var rest = value.Kind == TypeKind.Tuple ? Store.ArrayOf(Store.Union(value.Types.Skip(i))) : Store.ArrayOf(Store.IterationElementType(value) ?? Store.Error);
                        AssignElement(sp.Expression, rest, rhs);
                        continue;
                    }

                    TypeSymbol et = value.Kind == TypeKind.Tuple && i < value.Types.Count ? value.Types[i] : (value.Kind == TypeKind.Tuple ? Store.Error : (Store.IterationElementType(value) ?? Store.Error));
                    if (value.Kind == TypeKind.Tuple && i >= value.Types.Count)
                    {
                        Err("TS2493", $"Tuple type '{value}' of length '{value.Types.Count}' has no element at index '{i}'.", el);
                    }

                    AssignElement(el, et, rhs);
                }

                break;
        }
    }

    private void AssignElement(Expression target, TypeSymbol value, Node rhs)
    {
        if (target is AssignmentExpression { Operator: "=" } withDefault)
        {
            var dt = CheckExpr(withDefault.Right, value);
            CheckWriteTarget(withDefault.Left, Store.Union(RemoveFromUnion(value, x => x.Kind == TypeKind.Undefined), dt), rhs);
            return;
        }

        if (target is ObjectLiteral or ArrayLiteral)
        {
            AssignPattern(target, value, rhs);
            return;
        }

        CheckWriteTarget(target, value, rhs);
    }

    /// <summary>Validates a write to <paramref name="target"/> (const, readonly, ownership) and that <paramref name="value"/> fits.</summary>
    private void CheckWriteTarget(Expression target, TypeSymbol? value, Node rhs, bool isDelete = false)
    {
        DeepSource.Check();
        target = Unparen(target);
        switch (target)
        {
            case NonNullExpression nn:
                CheckWriteTarget(nn.Expression, value, rhs, isDelete);
                return;
            case Identifier id:
                {
                    var sym = CurrentScope.LookupValue(id.Name);
                    if (sym is null)
                    {
                        Err("TS2304", $"Cannot find name '{id.Name}'." + SuggestName(id.Name), id);
                        return;
                    }

                    var r = sym.Resolved();
                    if (r.IsConst)
                    {
                        Err("TS2588", $"Cannot assign to '{id.Name}' because it is a constant.", id);
                        return;
                    }

                    if (r.Kind == SymKind.Import || sym.Kind == SymKind.Import)
                    {
                        Err("TS2632", $"Cannot assign to '{id.Name}' because it is an import.", id);
                        return;
                    }

                    if (r.Kind is SymKind.Function or SymKind.Class or SymKind.Enum && !isDelete)
                    {
                        Err("TS2630", $"Cannot assign to '{id.Name}' because it is a {(r.Kind == SymKind.Function ? "function" : r.Kind == SymKind.Class ? "class" : "enum")}.", id);
                        return;
                    }

                    var declared = sym.GetValueType() ?? Store.Error;
                    if (!Speculating)
                    {
                        r.LastAssignment = Math.Max(r.LastAssignment, target.Span.Start + 1);
                    }

                    if (value is not null)
                    {
                        CheckAssignable(value, declared, rhs);
                        string key = SymKey(sym);
                        _ctx.Flow.Invalidate(key);
                        _ctx.Flow.Assigned.Add(key);
                        if (r.Auto != AutoKind.None)
                        {
                            AssignEvolving(r, value, rhs);
                            NoteAssignedInTry(key);
                            return;
                        }

                        var nar = NarrowByAssignment(declared, value);
                        if (!ReferenceEquals(nar, declared))
                        {
                            _ctx.Flow.Set(key, nar, r.IsConst);
                        }

                        NoteAssignedInTry(key);
                    }

                    return;
                }

            case MemberExpression m:
                CheckMemberWrite(m, value, rhs);
                return;
            case ElementAccessExpression ea:
                CheckElementWrite(ea, value, rhs);
                return;
            case ObjectLiteral or ArrayLiteral when value is not null:
                AssignPattern(target, value, rhs);
                return;
        }

        Err("TS2364", "The left-hand side of an assignment expression must be a variable or a property access.", target);
    }

    private void CheckMemberWrite(MemberExpression m, TypeSymbol? value, Node rhs)
    {
        TypeSymbol ot;
        if (m.Object is SuperExpression)
        {
            ot = _ctx.SuperInstance ?? Store.Error;
        }
        else
        {
            var ot0 = CheckExpr(m.Object, null);
            bool sc = _shortCircuited.Contains(m.Object);
            if (m.IsOptional)
            {
                Err("TS2779", "The left-hand side of an assignment expression may not be an optional property access.", m);
            }

            ot = PrepareReceiver(m.Object, ot0, false, ref sc) ?? Store.Error;
        }

        if (ot.IsError || ot.Kind == TypeKind.Any)
        {
            return;
        }

        string name = MemberName(m.Property);
        var member = Store.FindProperty(ot, name);
        TypeSymbol declared;
        if (member is null && Session.Symbols?.ResolveMember(ot, name, null) is not null)
        {
            Err("TS2540", $"Cannot assign to '{name}' because it is a read-only property.", m.Property);
            return;
        }
        else if (member is null)
        {
            ReportMissingProperty(ot, name, m.Property);
            return;
        }
        else
        {
            _memberOf[m] = member;
            CheckAccess(member, m.Property, name);
            declared = Store.MemberTypeFor(member, ot);
            if (member.IsOptional)
            {
                declared = Store.Union(declared, Store.Undefined);
            }

            bool inCtorOfOwner = _ctx.Fn is { IsConstructor: true } && m.Object is ThisExpression && member.Owner is not null && _ctx.Classes.Count > 0 && ReferenceEquals(_ctx.Classes[^1].Declaration, member.Owner.Declaration);
            if ((member.IsReadonly || member.IsGetterOnly || member.Kind == MemberKind.Method && false) && !inCtorOfOwner)
            {
                Err("TS2540", $"Cannot assign to '{name}' because it is a read-only property.", m.Property);
                return;
            }
        }

        CheckFieldOwnership(m, member);
        if (value is not null)
        {
            CheckAssignable(value, declared, rhs);
            if (RefKey(m) is { } key)
            {
                _ctx.Flow.Invalidate(key);
                _ctx.Flow.Assigned.Add(key);
                var nar = NarrowByAssignment(declared, value);
                if (!ReferenceEquals(nar, declared))
                {
                    _ctx.Flow.Set(key, nar, false);
                }

                NoteAssignedInTry(key);
            }
        }
    }

    private void CheckAccessIfMemberKey(TypeSymbol receiver, MemberSymbol member, ElementAccessExpression ea)
    {
        if (IsMemberKey(receiver, member.Name))
        {
            CheckAccess(member, ea.Index, member.Name);
        }
    }

    private void CheckElementWrite(ElementAccessExpression ea, TypeSymbol? value, Node rhs)
    {
        _arrayOperands.Add(Unparen(ea.Object));
        var ot = CheckExpr(ea.Object, null);
        var idx = CheckExpr(ea.Index, null);
        if (ot.IsError || ot.Kind == TypeKind.Any)
        {
            return;
        }

        if (Store.Constituents(ot).Any(x => TypeStore.IsReadonlyArrayReference(x) || (x.Kind == TypeKind.Tuple && x.IsReadonlyTuple)))
        {
            Err("TS2542", $"Index signature in type '{ot}' only permits reading.", ea);
            return;
        }

        if (idx.Kind == TypeKind.StringLiteral && Store.FindProperty(ot, (string)idx.Value!) is { } member)
        {
            if (member.IsReadonly || member.IsGetterOnly)
            {
                Err("TS2540", $"Cannot assign to '{member.Name}' because it is a read-only property.", ea.Index);
                return;
            }

            _memberOf[ea] = member;
            CheckAccessIfMemberKey(ot, member, ea);
            CheckFieldOwnership(ea, member);
        }
        else if (idx.Kind == TypeKind.StringLiteral && IsMemberKey(ot, (string)idx.Value!))
        {
            var name = (string)idx.Value!;
            if (Session.Symbols!.ResolveMember(ot, name, null) is not null)
            {
                Err("TS2540", $"Cannot assign to '{name}' because it is a read-only property.", ea.Index);
            }
            else
            {
                ReportMissingProperty(ot, name, ea.Index);
            }

            return;
        }
        else
        {
            if (Store.Apparent(ot) is { } ap && (ap.StringIndex?.IsReadonly == true || ap.NumberIndex?.IsReadonly == true))
            {
                Err("TS2542", $"Index signature in type '{ot}' only permits reading.", ea);
                return;
            }

            CheckFieldOwnership(ea.Object, null);
        }

        var declared = ElementType(ot, idx, ea);
        if (value is not null)
        {
            GrowEvolvingArray(ea.Object, [value]);
            CheckAssignable(value, declared, rhs);
            if (RefKey(ea) is { } key)
            {
                _ctx.Flow.Invalidate(key);
                _ctx.Flow.Assigned.Add(key);
                NoteAssignedInTry(key);
            }
        }
    }

    /// <summary>The host's owned-field rule: properties of such a class are written, directly or through them, only from that class or a subclass.</summary>
    private void CheckFieldOwnership(Expression target, MemberSymbol? member)
    {
        var extension = Session.Universe.Extension;
        if (member?.Owner is { Kind: TypeKind.Class } owner && member.Kind == MemberKind.Property && !IsAllowedWriter(owner) && extension.AskHasOwnedFields(owner))
        {
            var direct = extension.AskOwnedFieldWrite(member.Name, owner, through: false);
            Err(direct.Code, direct.Message, target);
            return;
        }

        // a write through an owned field (`x.config.name = y`) is rejected too
        var e = target;
        while (true)
        {
            e = e switch
            {
                MemberExpression me => me.Object,
                ElementAccessExpression ea => ea.Object,
                NonNullExpression nn => nn.Expression,
                ParenthesizedExpression p => p.Expression,
                _ => null!,
            };
            if (e is null)
            {
                break;
            }

            if (_memberOf.TryGetValue(e, out var pm) && pm.Owner is { Kind: TypeKind.Class } po && pm.Kind == MemberKind.Property && !IsAllowedWriter(po) && extension.AskHasOwnedFields(po))
            {
                var through = extension.AskOwnedFieldWrite(pm.Name, po, through: true);
                Err(through.Code, through.Message, target);
                return;
            }
        }
    }

    private bool IsAllowedWriter(TypeSymbol owner) => _ctx.Classes.Any(c => TypeStore.DerivesFrom(c, owner));
}
