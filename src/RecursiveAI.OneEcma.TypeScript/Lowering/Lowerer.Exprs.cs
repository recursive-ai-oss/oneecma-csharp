using System.Globalization;
using System.Numerics;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;
using Es = RecursiveAI.OneEcma.Syntax;
using F = RecursiveAI.OneEcma.Syntax.SyntaxFactory;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

internal sealed partial class Lowerer
{
    /// <summary>Names of the class bodies being lowered, innermost last; the access guard passes the innermost as the caller's class.</summary>
    private readonly List<string?> _classNames = [];

    private static Expression StripTypes(Expression e)
    {
        while (true)
        {
            switch (e)
            {
                case AsExpression a: e = a.Expression; break;
                case SatisfiesExpression s: e = s.Expression; break;
                case NonNullExpression n: e = n.Expression; break;
                case TypeAssertionExpression t: e = t.Expression; break;
                case ParenthesizedExpression p: e = p.Expression; break;
                default: return e;
            }
        }
    }

    private List<Es.Node> LowerArgs(IReadOnlyList<Expression> args) =>
        [.. args.Select(a => a is SpreadElement sp ? F.SpreadElement(Lower(sp.Expression), Sp(sp)) : (Es.Node)Lower(a))];

    private Es.Expression Lower(Expression e)
    {
        DeepSource.Check();
        switch (e)
        {
            case MemberExpression or ElementAccessExpression or CallExpression when IsChain(e):
                return F.ChainExpression(LowerSpine(e), Sp(e));
            case MemberExpression or ElementAccessExpression or CallExpression:
                return LowerSpine(e);
        }

        switch (e)
        {
            case Identifier id:
                if (_enumMembers is not null && _enumMembers.Contains(id.Name))
                {
                    return F.MemberExpression(F.Identifier(_enumName!, Sp(id)), F.StringLiteral(id.Name, Sp(id)), true, false, Sp(id));
                }

                if (id.NamespaceQualifier is { } space)
                {
                    return F.MemberExpression(F.Identifier(space.ObjectName, Sp(id)), F.Identifier(id.Name, Sp(id)), false, false, Sp(id));
                }

                return F.Identifier(id.Name, Sp(id));
            case LiteralExpression l:
                return LowerLiteral(l);
            case TemplateExpression t:
                return LowerTemplate(t);
            case TaggedTemplateExpression tt:
                return F.TaggedTemplate(Lower(tt.Tag), LowerTemplate(tt.Template), Sp(tt));
            case ArrayLiteral a:
                return F.ArrayLiteral(a.Elements.Select(el => el switch { null => null, SpreadElement sp => F.SpreadElement(Lower(sp.Expression), Sp(sp)), _ => (Es.Node)Lower(el) }), Sp(a));
            case ObjectLiteral o:
                return LowerObject(o);
            case FunctionExpression f:
                return Isolated(() => F.Function(f.Name is null ? null : F.Identifier(f.Name.Name, Sp(f.Name)), LowerParams(f.Parameters), LowerBlock(f.Body), f.IsAsync, f.IsGenerator, false, Sp(f), false, _m.SignatureOf(f)));
            case ArrowFunction af:
                return LowerArrow(af);
            case ClassExpression ce:
                return LowerClassExpression(ce);
            case UnaryExpression { Operator: "delete" } du when StripTypes(du.Operand) is MemberExpression or ElementAccessExpression:
                return F.UnaryExpression(Es.UnaryOp.Delete, Spine(StripTypes(du.Operand), AccessMode.Delete), Sp(du));
            case UnaryExpression u:
                return F.UnaryExpression(UnaryOpOf(u), Lower(u.Operand), Sp(u));
            case UpdateExpression ue:
                return F.UpdateExpression(ue.Operator == "++", ue.IsPrefix, AssignTargetExpr(ue.Operand), Sp(ue));
            case BinaryExpression b:
                return LowerBinary(b);
            case AssignmentExpression asg:
                return F.AssignmentExpression(AssignOp(asg.Operator, asg), AssignTarget(asg.Left), Lower(asg.Right), Sp(asg));
            case ConditionalExpression c:
                return F.ConditionalExpression(Lower(c.Test), Lower(c.Consequent), Lower(c.Alternate), Sp(c));
            case NewExpression n:
                return F.NewExpression(Lower(n.Callee), LowerArgs(n.Arguments), Sp(n));
            case SequenceExpression s:
                return F.SequenceExpression(s.Expressions.Select(Lower), Sp(s));
            case YieldExpression y:
                if (_frame)
                {
                    // a generator suspends at `yield` while the consumer's code runs: suspend the activation there and resume it after.
                    // `yield*` hands control to another iterator for many steps, so the delegate is wrapped to suspend before each step.
                    var ysp = Sp(y);
                    Es.Expression arg = y.Argument is null ? F.UnaryExpression(Es.UnaryOp.Void, F.NumberLiteral(0, ysp), ysp) : Lower(y.Argument);
                    Es.Expression inner = y.IsDelegate
                        ? F.YieldExpression(Rt(TsLowering.IterateName, ysp, F.Identifier(FrameVar, ysp), arg, F.BooleanLiteral(_asyncGen, ysp)), true, ysp)
                        : F.YieldExpression(Rt(TsLowering.SuspendName, ysp, F.Identifier(FrameVar, ysp), arg), false, ysp);
                    return Rt(TsLowering.ResumeName, ysp, F.Identifier(FrameVar, ysp), inner);
                }

                return F.YieldExpression(y.Argument is null ? null : Lower(y.Argument), y.IsDelegate, Sp(y));
            case AwaitExpression aw:
                if (_frame)
                {
                    // keep the activation across the suspension (see instrumented classes in Lowerer.Classes)
                    var sp = Sp(aw);
                    var frame = F.Identifier(FrameVar, sp);
                    return Rt(TsLowering.ResumeName, sp, frame, F.AwaitExpression(Rt(TsLowering.SuspendName, sp, F.Identifier(FrameVar, sp), Lower(aw.Argument)), sp));
                }

                return F.AwaitExpression(Lower(aw.Argument), Sp(aw));
            case ThisExpression:
                return F.ThisExpression(Sp(e));
            case SuperExpression:
                return F.SuperExpression(Sp(e));
            case MetaProperty mp:
                return F.MetaProperty(mp.Meta, mp.Property, Sp(mp));
            case ImportCall ic:
                return F.ImportCall(ic.Argument is LiteralExpression { Kind: LiteralKind.String } lit ? F.StringLiteral(ResolveSpecifier(lit.Value), Sp(lit)) : Lower(ic.Argument), ic.Options is null ? null : Lower(ic.Options), Sp(ic));
            case ParenthesizedExpression pe:
                return LowerParenthesized(pe);
            case AsExpression a2:
                return Lower(a2.Expression);
            case SatisfiesExpression s2:
                return Lower(s2.Expression);
            case NonNullExpression nn:
                return Lower(nn.Expression);
            case TypeAssertionExpression ta:
                return Lower(ta.Expression);
            case InstantiationExpression ie:
                return Lower(ie.Expression);
        }

        throw new LoweringException($"cannot lower expression {e.GetType().Name} at line {e.Span.Line}");
    }

    /// <summary>
    /// Parentheses carry no tree node, but a unary or await operand of <c>**</c> must keep them: <c>(-2) ** 2</c> is legal, <c>-2 ** 2</c> a SyntaxError.
    /// </summary>
    private Es.Expression LowerParenthesized(ParenthesizedExpression pe)
    {
        DeepSource.Check();
        switch (StripTypes(pe.Expression))
        {
            case UnaryExpression u:
                return F.UnaryExpression(UnaryOpOf(u), Lower(u.Operand), Sp(u), true);
            case AwaitExpression aw:
                return F.AwaitExpression(Lower(aw.Argument), Sp(aw), true);
            case BinaryExpression { Operator: "&&" or "||" or "??" } logical:
                // `??` may only sit beside `||` and `&&` in parentheses
                var op = logical.Operator == "&&" ? Es.LogicalOp.And : logical.Operator == "||" ? Es.LogicalOp.Or : Es.LogicalOp.Coalesce;
                return F.LogicalExpression(op, Lower(logical.Left), Lower(logical.Right), Sp(logical), true);
        }

        return Lower(pe.Expression);
    }

    /// <summary>Lowers code where <c>this</c> is no longer the instance (a function expression, a nested function): no activations.</summary>
    private T Isolated<T>(Func<T> lower)
    {
        var saved = (_activationThis, _frame, _asyncGen);
        _activationThis = false;
        _frame = false;
        _asyncGen = false;
        try
        {
            return lower();
        }
        finally
        {
            (_activationThis, _frame, _asyncGen) = saved;
        }
    }

    private Es.FunctionNode LowerArrow(ArrowFunction af)
    {
        if (!_activationThis)
        {
            return F.Function(null, LowerParams(af.Parameters), af.Body is Block ab ? LowerBlock(ab) : Lower((Expression)af.Body), af.IsAsync, false, true, Sp(af), false, _m.SignatureOf(af));
        }

        // an arrow inside a tracked class keeps the instance as `this`, so it gets its own activation whenever it runs
        var saved = _frame;
        _frame = true;
        try
        {
            var span = Sp(af);
            Es.Node body = af.Body is Block block
                ? Framed(LowerList(block.Statements), Sp(block))
                : Framed([F.ReturnStatement(Returned(Lower((Expression)af.Body), span), span)], span);
            return F.Function(null, LowerParams(af.Parameters), body, af.IsAsync, false, true, span, false, _m.SignatureOf(af));
        }
        finally
        {
            _frame = saved;
        }
    }

    private static Es.UnaryOp UnaryOpOf(UnaryExpression u) => u.Operator switch
    {
        "!" => Es.UnaryOp.Not,
        "~" => Es.UnaryOp.BitwiseNot,
        "+" => Es.UnaryOp.Plus,
        "-" => Es.UnaryOp.Minus,
        "typeof" => Es.UnaryOp.Typeof,
        "void" => Es.UnaryOp.Void,
        "delete" => Es.UnaryOp.Delete,
        _ => throw new LoweringException($"unary operator {u.Operator} at line {u.Span.Line}"),
    };

    // ---------- optional chains ----------

    /// <summary>True when an optional link sits on the call/member spine below <paramref name="e"/> (so the whole chain wraps in one ChainExpression).</summary>
    private static bool IsChain(Expression e)
    {
        while (true)
        {
            switch (e)
            {
                case MemberExpression { IsOptional: true } or ElementAccessExpression { IsOptional: true } or CallExpression { IsOptional: true }:
                    return true;
                case MemberExpression m: e = m.Object; break;
                case ElementAccessExpression ea: e = ea.Object; break;
                case CallExpression c: e = c.Callee; break;
                case NonNullExpression nn: e = nn.Expression; break;
                default: return false;
            }
        }
    }

    /// <summary>A link of the chain: lowered without its own ChainExpression wrapper.</summary>
    private Es.Expression Spine(Expression e, int mode = AccessMode.Read) => e switch
    {
        MemberExpression or ElementAccessExpression or CallExpression => LowerSpine(e, mode),
        NonNullExpression nn => Spine(nn.Expression, mode),
        _ => Lower(e),
    };

    /// <summary><paramref name="mode"/>: how the final member is used (<see cref="AccessMode"/>); the receivers below it are always reads.</summary>
    private Es.Expression LowerSpine(Expression e, int mode = AccessMode.Read)
    {
        DeepSource.Check();
        switch (e)
        {
            case MemberExpression m:
                {
                    var obj = Guard(m.Object, m.Property is Identifier pi ? F.StringLiteral(pi.Name, Sp(pi)) : null, Spine(m.Object), mode);
                    Es.Node prop = m.Property is PrivateIdentifier pr ? F.PrivateIdentifier(pr.Name, Sp(pr)) : F.Identifier(((Identifier)m.Property).Name, Sp(m.Property));
                    return F.MemberExpression(obj, prop, false, m.IsOptional, Sp(m));
                }

            case ElementAccessExpression ea:
                {
                    var obj = Spine(ea.Object);
                    var key = Lower(ea.Index);
                    // a literal that is no string names no member, and lowering the receiver twice for it would double the work at every
                    // link of `a[0][0][0]`
                    if (GuardKey(ea.Index) is null && StripTypes(ea.Index) is not LiteralExpression && NeedsGuard(ea.Object) && IsSimpleReceiver(ea.Object))
                    {
                        // an arbitrary key expression: evaluated once, by the guard, which hands the key back (the receiver is a plain reference, so naming it twice is free)
                        var cls0 = ClassContext(ea.Object);
                        key = F.CallExpression(F.Identifier(TsLowering.KeyGuardName, Sp(ea)), [Spine(ea.Object), key, cls0, F.NumberLiteral(mode, Sp(ea))], false, Sp(ea));
                        return F.MemberExpression(obj, key, true, ea.IsOptional, Sp(ea));
                    }

                    var guarded = Guard(ea.Object, GuardKey(ea.Index), obj, mode);
                    return F.MemberExpression(guarded, key, true, ea.IsOptional, Sp(ea));
                }

            case CallExpression c:
                {
                    var callee = Spine(c.Callee);
                    if (_sites?.Invoke(_m, c) is { } site)
                    {
                        callee = F.CallExpression(F.Identifier(TsLowering.SiteWrapperName, Sp(c.Callee)), [F.NumberLiteral(site, Sp(c.Callee)), callee], false, Sp(c.Callee));
                    }

                    return F.CallExpression(callee, LowerArgs(c.Arguments), c.IsOptional, Sp(c));
                }
        }

        throw new LoweringException($"cannot lower {e.GetType().Name} at line {e.Span.Line}");
    }

    // ---------- TS private/protected at run time ----------

    /// <summary>
    /// The checker rejects private/protected access it can see. A receiver typed <c>any</c> (JSON, untyped data, casts) it cannot judge, so the
    /// access goes through <c>__tsAccess(obj, key, enclosingClass)</c>, which returns <c>obj</c> or throws. Only a literal key or a plain identifier key is guarded (re-evaluating it is free of side effects).
    /// </summary>
    private Es.Expression Guard(Expression receiver, Es.Expression? key, Es.Expression lowered, int mode = AccessMode.Read)
    {
        if (key is null || !NeedsGuard(receiver))
        {
            return lowered;
        }

        var args = new List<Es.Node> { lowered, key, ClassContext(receiver) };
        if (mode != AccessMode.Read)
        {
            args.Add(F.NumberLiteral(mode, Sp(receiver)));
        }

        return F.CallExpression(F.Identifier(TsLowering.AccessGuardName, Sp(receiver)), args, false, Sp(receiver));
    }

    /// <summary>
    /// A receiver the checker could not judge member access on: typed <c>any</c>, or a cast site (`(x as Foo).m`, `(x as unknown as { m: number }).m`), where the
    /// static type is whatever the cast said. A value laundered through a variable first is not tracked.
    /// </summary>
    private bool NeedsGuard(Expression receiver)
    {
        if (!_options.AccessGuards)
        {
            return false;
        }

        // a bare `this` is typed by its class; `(this as any)` is a cast like any other and goes through the guard
        var bare = receiver;
        while (bare is ParenthesizedExpression or NonNullExpression)
        {
            bare = bare is ParenthesizedExpression bp ? bp.Expression : ((NonNullExpression)bare).Expression;
        }

        if (bare is ThisExpression or SuperExpression)
        {
            return false;
        }

        if (Types.TryGetValue(receiver, out var t) && (t.Kind == TypeKind.Any || t.IsError))
        {
            return true;
        }

        var e = receiver;
        while (e is ParenthesizedExpression or NonNullExpression)
        {
            e = e is ParenthesizedExpression p ? p.Expression : ((NonNullExpression)e).Expression;
        }

        return e is TypeAssertionExpression || (e is AsExpression a && a.Type is not TypeReferenceType { NameText: "const" });
    }

    /// <summary>A receiver that can be lowered twice without running anything twice: names, `this` and member chains of them.</summary>
    private static bool IsSimpleReceiver(Expression e)
    {
        DeepSource.Check();
        e = StripTypes(e);
        return e switch
        {
            Identifier or ThisExpression => true,
            MemberExpression m => IsSimpleReceiver(m.Object),
            ElementAccessExpression { Index: LiteralExpression } ea => IsSimpleReceiver(ea.Object),
            _ => false,
        };
    }

    private Es.Expression ClassContext(Expression at)
    {
        string? cls = _classNames.Count > 0 ? _classNames[^1] : null;
        return cls is null ? F.UnaryExpression(Es.UnaryOp.Void, F.NumberLiteral(0, Sp(at)), Sp(at)) : F.Identifier(cls, Sp(at));
    }

    /// <summary>
    /// `const { secret } = value` reads <c>secret</c> from <c>value</c>: when the checker could not judge that, each named key goes through the access guard first
    /// (the initializer is evaluated once, as the innermost argument).
    /// </summary>
    private Es.Expression GuardDestructure(Expression? pattern, Expression? source, Es.Expression lowered)
    {
        if (source is null || pattern is not ObjectBindingPattern op || !NeedsGuard(source))
        {
            return lowered;
        }

        foreach (var el in op.Elements.Where(el => !el.IsRest))
        {
            string? name = el.PropertyName switch { null => (el.Name as Identifier)?.Name, Identifier i => i.Name, LiteralExpression { Kind: LiteralKind.String } l => l.Value, _ => null };
            if (name is not null)
            {
                lowered = F.CallExpression(F.Identifier(TsLowering.AccessGuardName, Sp(el)), [lowered, F.StringLiteral(name, Sp(el)), ClassContext(source)], false, Sp(el));
            }
        }

        return lowered;
    }

    private static Es.Expression? GuardKey(Expression index) => StripTypes(index) switch
    {
        LiteralExpression { Kind: LiteralKind.String } l => F.StringLiteral(l.Value, Sp(l)),
        Identifier { NamespaceQualifier: null } id => F.Identifier(id.Name, Sp(id)),
        _ => null,
    };

    // ---------- operators ----------

    private Es.Expression LowerBinary(BinaryExpression b)
    {
        Es.Node left = b.Left is PrivateIdentifier p ? F.PrivateIdentifier(p.Name, Sp(p)) : Lower(b.Left);
        var right = Lower(b.Right);
        switch (b.Operator)
        {
            case "&&": return F.LogicalExpression(Es.LogicalOp.And, (Es.Expression)left, right, Sp(b));
            case "||": return F.LogicalExpression(Es.LogicalOp.Or, (Es.Expression)left, right, Sp(b));
            case "??": return F.LogicalExpression(Es.LogicalOp.Coalesce, (Es.Expression)left, right, Sp(b));
        }

        Es.BinaryOp op = b.Operator switch
        {
            "+" => Es.BinaryOp.Add,
            "-" => Es.BinaryOp.Subtract,
            "*" => Es.BinaryOp.Multiply,
            "/" => Es.BinaryOp.Divide,
            "%" => Es.BinaryOp.Remainder,
            "**" => Es.BinaryOp.Exponent,
            "==" => Es.BinaryOp.Equal,
            "!=" => Es.BinaryOp.NotEqual,
            "===" => Es.BinaryOp.StrictEqual,
            "!==" => Es.BinaryOp.StrictNotEqual,
            "<" => Es.BinaryOp.LessThan,
            "<=" => Es.BinaryOp.LessThanOrEqual,
            ">" => Es.BinaryOp.GreaterThan,
            ">=" => Es.BinaryOp.GreaterThanOrEqual,
            "<<" => Es.BinaryOp.ShiftLeft,
            ">>" => Es.BinaryOp.ShiftRight,
            ">>>" => Es.BinaryOp.UnsignedShiftRight,
            "&" => Es.BinaryOp.BitwiseAnd,
            "|" => Es.BinaryOp.BitwiseOr,
            "^" => Es.BinaryOp.BitwiseXor,
            "in" => Es.BinaryOp.In,
            "instanceof" => Es.BinaryOp.Instanceof,
            _ => throw new LoweringException($"binary operator {b.Operator} at line {b.Span.Line}"),
        };
        return F.BinaryExpression(op, left, right, Sp(b));
    }

    private static Es.AssignOp AssignOp(string op, Node at) => op switch
    {
        "=" => Es.AssignOp.Assign,
        "+=" => Es.AssignOp.AddAssign,
        "-=" => Es.AssignOp.SubtractAssign,
        "*=" => Es.AssignOp.MultiplyAssign,
        "/=" => Es.AssignOp.DivideAssign,
        "%=" => Es.AssignOp.RemainderAssign,
        "**=" => Es.AssignOp.ExponentAssign,
        "<<=" => Es.AssignOp.ShiftLeftAssign,
        ">>=" => Es.AssignOp.ShiftRightAssign,
        ">>>=" => Es.AssignOp.UnsignedShiftRightAssign,
        "&=" => Es.AssignOp.BitwiseAndAssign,
        "|=" => Es.AssignOp.BitwiseOrAssign,
        "^=" => Es.AssignOp.BitwiseXorAssign,
        "&&=" => Es.AssignOp.AndAssign,
        "||=" => Es.AssignOp.OrAssign,
        "??=" => Es.AssignOp.CoalesceAssign,
        _ => throw new LoweringException($"assignment operator {op} at line {at.Span.Line}"),
    };

    // ---------- literals ----------

    private static Es.Expression LowerLiteral(LiteralExpression l)
    {
        var sp = Sp(l);
        switch (l.Kind)
        {
            case LiteralKind.Null: return F.NullLiteral(sp);
            case LiteralKind.True: return F.BooleanLiteral(true, sp);
            case LiteralKind.False: return F.BooleanLiteral(false, sp);
            case LiteralKind.Number: return F.NumberLiteral(l.Number, sp);
            case LiteralKind.String: return F.StringLiteral(l.Value, sp);
            case LiteralKind.BigInt: return F.BigIntLiteral(ParseBigInt(l.Raw), sp);
            case LiteralKind.Regex:
                {
                    int slash = l.Raw.LastIndexOf('/');
                    return F.RegExpLiteral(l.Raw[1..slash], l.Raw[(slash + 1)..], sp);
                }
        }

        throw new LoweringException($"literal {l.Kind} at line {l.Span.Line}");
    }

    private static BigInteger ParseBigInt(string raw)
    {
        string s = raw.Replace("_", "", StringComparison.Ordinal).TrimEnd('n');
        if (s.Length > 2 && s[0] == '0' && s[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B')
        {
            int radix = s[1] is 'x' or 'X' ? 16 : s[1] is 'o' or 'O' ? 8 : 2;
            BigInteger v = 0;
            foreach (char c in s[2..])
            {
                v = v * radix + Convert.ToInt32(c.ToString(), 16);
            }

            return v;
        }

        return BigInteger.Parse(s, CultureInfo.InvariantCulture);
    }

    private Es.TemplateLiteral LowerTemplate(TemplateExpression t)
    {
        var quasis = new List<Es.TemplateElement>();
        for (int i = 0; i < t.Quasis.Count; i++)
        {
            quasis.Add(F.TemplateElement(t.Quasis[i].Cooked, t.Quasis[i].Raw, i == t.Quasis.Count - 1, Sp(t)));
        }

        return F.TemplateLiteral(quasis, t.Expressions.Select(Lower), Sp(t));
    }

    // ---------- objects ----------

    private (Es.Node Key, bool Computed) PropKey(Node n) => n switch
    {
        Identifier i => (F.Identifier(i.Name, Sp(i)), false),
        LiteralExpression { Kind: LiteralKind.String } l => (F.StringLiteral(l.Value, Sp(l)), false),
        LiteralExpression { Kind: LiteralKind.Number } l => (F.NumberLiteral(l.Number, Sp(l)), false),
        LiteralExpression { Kind: LiteralKind.BigInt } l => (F.BigIntLiteral(ParseBigInt(l.Raw), Sp(l)), false),
        PrivateIdentifier p => (F.PrivateIdentifier(p.Name, Sp(p)), false),
        ComputedPropertyName c => (Lower(c.Expression), true),
        _ => throw new LoweringException($"property key {n.GetType().Name} at line {n.Span.Line}"),
    };

    private Es.ObjectLiteral LowerObject(ObjectLiteral o)
    {
        var props = new List<Es.Node>();
        foreach (var p in o.Properties)
        {
            switch (p)
            {
                case PropertyAssignment pa:
                    {
                        var (k, c) = PropKey(pa.Name);
                        props.Add(F.Property(Es.PropertyKind.Init, k, c, Lower(pa.Value), false, Sp(pa)));
                        break;
                    }

                case ShorthandProperty sh:
                    props.Add(F.Property(Es.PropertyKind.Init, F.Identifier(sh.Name.Name, Sp(sh.Name)), false, ShorthandValue(sh), sh.Name.NamespaceQualifier is null && (_enumMembers is null || !_enumMembers.Contains(sh.Name.Name)), Sp(sh)));
                    break;
                case SpreadElement sp:
                    props.Add(F.SpreadElement(Lower(sp.Expression), Sp(sp)));
                    break;
                case MethodDeclaration md:
                    {
                        var (k, c) = PropKey(md.Name);
                        var fn = Isolated(() => F.Function(null, LowerParams(md.Parameters), LowerBlock(md.Body!), md.IsAsync, md.IsGenerator, false, Sp(md), false, _m.SignatureOf(md)));
                        props.Add(F.Property(Es.PropertyKind.Method, k, c, fn, false, Sp(md)));
                        break;
                    }

                case AccessorDeclaration ad:
                    {
                        var (k, c) = PropKey(ad.Name);
                        var fn = Isolated(() => F.Function(null, LowerParams(ad.Parameters), LowerBlock(ad.Body!), false, false, false, Sp(ad), false, _m.SignatureOf(ad)));
                        props.Add(F.Property(ad.IsGetter ? Es.PropertyKind.Get : Es.PropertyKind.Set, k, c, fn, false, Sp(ad)));
                        break;
                    }

                default:
                    throw new LoweringException($"object member {p.GetType().Name} at line {p.Span.Line}");
            }
        }

        return F.ObjectLiteral(props, Sp(o));
    }

    private Es.Expression ShorthandValue(ShorthandProperty sh)
    {
        // an enum member used as `{ A }` inside the enum body needs the qualified read
        var id = Lower(sh.Name);
        return id;
    }
}
