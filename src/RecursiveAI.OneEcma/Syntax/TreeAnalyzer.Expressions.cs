using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

internal sealed partial class TreeAnalyzer
{
    private enum SuperUse
    {
        None,
        Call,
        Member,
    }

    // ---- identifiers -----------------------------------------------------------------------

    private bool CheckReservedWord(Identifier id)
    {
        if (!Keywords.IsReserved(id.Name))
        {
            return false;
        }

        Report("unexpected-token", id.Name == "enum" ? Messages.UnexpectedReserved : UnexpectedTokenMessage(id.Name), id.Start, id.End);
        return true;
    }

    /// <summary>Checks an identifier used as an IdentifierReference or label (ECMA-262 13.1.1 Early Errors).</summary>
    private void CheckIdentifierReference(Identifier id)
    {
        if (CheckReservedWord(id))
        {
            return;
        }

        if (!IdentifierRules.IsValid(id.Name, false, _strict, _module, _fn.IsGenerator, _fn.IsAsync, _fn.InStaticBlock, out string code, out string message, out bool awaitIdent))
        {
            Report(code, message, id.Start, id.End);
        }
        else if (awaitIdent && _fn.AwaitIdentPos < 0)
        {
            _fn.AwaitIdentPos = id.Start;
        }
    }

    /// <summary>Checks an identifier used as a BindingIdentifier (adds the strict-mode <c>eval</c>/<c>arguments</c> rule, 13.1.1).</summary>
    private void CheckBindingIdentifier(Identifier id)
    {
        CheckIdentifierReference(id);
        if (_strict && id.Name is "eval" or "arguments")
        {
            Report("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, id.Start, id.End);
        }
    }

    private void VisitIdentifierReference(Identifier id)
    {
        CheckIdentifierReference(id);
        if (id.Name == "arguments")
        {
            if (_fn.InClassFieldInit)
            {
                Report("arguments-in-field", Messages.ArgumentsInClassField, id.Start, id.End);
            }

            _fn.MarkUsesArguments();
        }
    }

    // ---- expressions -----------------------------------------------------------------------

    private Expression VisitExpr(Expression e)
    {
        Enter(e);
        try
        {
            return VisitExprSpine(e);
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>The operand a long chain of the same kind of node continues through; the parser reads these chains in loops, so the analysis does too.</summary>
    private static Expression? SpineChild(Expression x) => x switch
    {
        BinaryExpression { Left: Expression l } => l,
        LogicalExpression l => l.Left,
        MemberExpression m => m.Object,
        CallExpression c => c.Callee,
        TaggedTemplate t => t.Tag,
        ChainExpression ch => ch.Expression,
        _ => null,
    };

    private Expression VisitExprSpine(Expression e)
    {
        List<Expression>? spine = null;
        Expression cur = e;
        while (SpineChild(cur) is { } child)
        {
            (spine ??= []).Add(cur);
            cur = child;
        }

        SuperUse use = SuperUse.None;
        if (spine is { Count: > 0 })
        {
            Expression top = spine[^1];
            if (top is MemberExpression m && ReferenceEquals(m.Object, cur))
            {
                use = SuperUse.Member;
            }
            else if (top is CallExpression c && ReferenceEquals(c.Callee, cur))
            {
                use = SuperUse.Call;
            }
        }

        Expression result = VisitLeaf(cur, use);
        if (spine is not null)
        {
            for (int i = spine.Count - 1; i >= 0; i--)
            {
                result = Combine(spine[i], result);
            }
        }

        return result;
    }

    /// <summary>Visits the rest of a node on a spine once its spine operand has been visited.</summary>
    private Expression Combine(Expression node, Expression child)
    {
        switch (node)
        {
            case BinaryExpression b:
                {
                    if (b.Operator == BinaryOp.Exponent && b.Left is UnaryExpression or AwaitExpression && !((Expression)b.Left).IsParenthesized)
                    {
                        Report("unary-before-exponent", Messages.UnaryBeforeExponent, b.Left.Start, b.Left.End);
                    }

                    Expression right = VisitExpr(b.Right);
                    return Finish(b, child, right);
                }

            case LogicalExpression l:
                {
                    Expression right = VisitExpr(l.Right);
                    CheckLogicalMixing(l);
                    return Finish(l, child, right);
                }

            case MemberExpression m:
                {
                    Node prop = m.Property;
                    if (m.Computed)
                    {
                        prop = VisitExpr((Expression)m.Property);
                    }
                    else if (prop is PrivateIdentifier pi)
                    {
                        ClassCtx.RecordReference(_classes, pi.Name, pi.Span, this);
                        if (m.Object is SuperExpression)
                        {
                            Report("super-private", Messages.SuperUnexpected, prop.Start, prop.End);
                        }
                    }

                    return Finish(m, child, prop);
                }

            case CallExpression c:
                {
                    List<Node?> args = VisitArguments(c.Arguments);
                    bool candidate = !c.IsOptional && c.Callee is Identifier { Name: "eval", IsParenthesized: false };
                    if (candidate)
                    {
                        MarkDirectEval();
                    }

                    bool same = ReferenceEquals(child, c.Callee) && candidate == c.IsDirectEvalCandidate;
                    for (int i = 0; same && i < args.Count; i++)
                    {
                        same = ReferenceEquals(args[i], c.Arguments[i]);
                    }

                    if (same)
                    {
                        return c;
                    }

                    return new CallExpression(c.Start, c.End, child, args!, c.IsOptional, candidate) { IsParenthesized = c.IsParenthesized };
                }

            case TaggedTemplate t:
                {
                    if (IsOptionalSpine(t.Tag))
                    {
                        Span token = t.Quasi.Quasis.Count > 0 ? t.Quasi.Quasis[0].Span : t.Quasi.Span;
                        Report("invalid-optional-template", Messages.InvalidOptionalTemplate, token.Start, token.End);
                    }

                    TemplateLiteral quasi = VisitTemplate(t.Quasi, tagged: true);
                    return Finish(t, child, quasi);
                }

            case ChainExpression ch:
                return Finish(ch, child);
            default:
                return node;
        }
    }

    /// <summary>True when an optional link (<c>?.</c>) lies on the chain of member accesses and calls that ends at <paramref name="tag"/>.</summary>
    private static bool IsOptionalSpine(Expression tag)
    {
        Expression? x = tag;
        while (x is not null)
        {
            switch (x)
            {
                case MemberExpression { IsOptional: true }:
                case CallExpression { IsOptional: true }:
                    return true;
                case MemberExpression m:
                    x = m.Object;
                    break;
                case CallExpression c:
                    x = c.Callee;
                    break;
                case TaggedTemplate t:
                    x = t.Tag;
                    break;
                default:
                    return false;
            }
        }

        return false;
    }

    // 13.13: `??` cannot be mixed with `||` or `&&` without parentheses.
    private void CheckLogicalMixing(LogicalExpression l)
    {
        if (l.Left is LogicalExpression { IsParenthesized: false } left && (l.Operator == LogicalOp.Coalesce) != (left.Operator == LogicalOp.Coalesce))
        {
            string text = OperatorText(l.Operator);
            int pos = FindToken(l.Left.End, l.Right.Start, text);
            if (pos < 0)
            {
                pos = l.Left.End;
            }

            Report("logical-mixing", "Unexpected token '" + text + "'", pos, pos + text.Length);
        }

        if (l.Right is LogicalExpression { IsParenthesized: false } right && (l.Operator == LogicalOp.Coalesce) != (right.Operator == LogicalOp.Coalesce))
        {
            string text = OperatorText(right.Operator);
            int pos = FindToken(right.Left.End, right.Right.Start, text);
            if (pos < 0)
            {
                pos = right.Start;
            }

            Report("logical-mixing", "Unexpected token '" + text + "'", pos, pos + 2);
        }
    }

    private static string OperatorText(LogicalOp op) => op switch { LogicalOp.Or => "||", LogicalOp.And => "&&", _ => "??" };

    private Expression VisitLeaf(Expression e, SuperUse use)
    {
        switch (e)
        {
            case Identifier id:
                VisitIdentifierReference(id);
                return id;
            case NumberLiteral or BigIntLiteral or StringLiteral or BooleanLiteral or NullLiteral:
                return e;
            case RegExpLiteral re:
                ValidateRegExp(re);
                return e;
            case TemplateLiteral tl:
                return VisitTemplate(tl, tagged: false);
            case ThisExpression:
                _fn.MarkUsesThis();
                return e;
            case SuperExpression sp:
                CheckSuper(sp, use);
                return e;
            case ArrayLiteral al:
                {
                    var kids = new List<Node?>(al.Elements.Count);
                    foreach (Node? el in al.Elements)
                    {
                        kids.Add(el is null ? null : VisitSpreadOrExpr(el));
                    }

                    return (Expression)FinishList(al, kids);
                }

            case ObjectLiteral ol:
                return VisitObjectLiteral(ol);
            case FunctionNode f:
                return VisitFunctionExpression(f);
            case ClassNode c:
                return VisitClass(c, declaration: false);
            case UnaryExpression u:
                {
                    Expression arg = VisitExpr(u.Argument);
                    if (u.Operator == UnaryOp.Delete)
                    {
                        CheckDelete(arg);
                    }

                    return Finish(u, arg);
                }

            case UpdateExpression up:
                {
                    Expression arg = VisitExpr(up.Argument);
                    CheckSimpleTarget(arg, up.IsPrefix ? Messages.InvalidPrefixTarget : Messages.InvalidPostfixTarget, allowCall: true);
                    return Finish(up, arg);
                }

            case BinaryExpression { Left: PrivateIdentifier pi } b:
                {
                    // 13.10: `#x in obj`
                    ClassCtx.RecordReference(_classes, pi.Name, pi.Span, this);
                    Expression right = VisitExpr(b.Right);
                    return Finish(b, pi, right);
                }

            case AssignmentExpression a:
                return VisitAssignment(a);
            case ConditionalExpression cond:
                {
                    Expression test = VisitExpr(cond.Test);
                    Expression cons = VisitExpr(cond.Consequent);
                    Expression alt = VisitExpr(cond.Alternate);
                    return Finish(cond, test, cons, alt);
                }

            case NewExpression n:
                return VisitNew(n);
            case SequenceExpression seq:
                {
                    var kids = new List<Node?>(seq.Expressions.Count);
                    foreach (Expression x in seq.Expressions)
                    {
                        kids.Add(VisitExpr(x));
                    }

                    return (Expression)FinishList(seq, kids);
                }

            case YieldExpression y:
                {
                    if (!_fn.IsGenerator)
                    {
                        Invalid(y, "a yield expression is written in a generator function");
                    }
                    else if (_fn.YieldPos < 0)
                    {
                        _fn.YieldPos = y.Start;
                    }

                    Expression? arg = y.Argument is null ? null : VisitExpr(y.Argument);
                    return Finish(y, arg);
                }

            case AwaitExpression aw:
                {
                    if (!_fn.IsAsync)
                    {
                        Report("await-outside-async", Messages.AwaitOutsideAsync, aw.Start, aw.Start + 5);
                    }
                    else if (_fn.AwaitPos < 0)
                    {
                        _fn.AwaitPos = aw.Start;
                    }

                    Expression arg = VisitExpr(aw.Argument);
                    return Finish(aw, arg);
                }

            case MetaProperty mp:
                if (mp.Meta == "new")
                {
                    if (!_fn.AllowNewTarget)
                    {
                        Report("new-target", Messages.NewTargetUnexpected, mp.Start, mp.End);
                    }

                    _fn.MarkUsesThis();
                }
                else if (!_module)
                {
                    Report("import-meta", Messages.ImportMetaOutsideModule, mp.Start, mp.End);
                }

                return mp;
            case ImportCall ic:
                {
                    Expression source = VisitExpr(ic.Source);
                    Expression? options = ic.Options is null ? null : VisitExpr(ic.Options);
                    return Finish(ic, source, options);
                }

            default:
                Invalid(e, "a " + e.Kind + " cannot be used as an expression");
                return e;
        }
    }

    private void CheckSuper(SuperExpression sp, SuperUse use)
    {
        bool allowed = use switch
        {
            SuperUse.Call => _fn.AllowSuperCall,
            SuperUse.Member => _fn.AllowSuperProperty,
            _ => false,
        };
        if (!allowed)
        {
            Report("super-unexpected", Messages.SuperUnexpected, sp.Start, sp.End);
        }

        _fn.MarkUsesThis();
    }

    private Node VisitSpreadOrExpr(Node n)
    {
        switch (n)
        {
            case SpreadElement s:
                return Finish(s, VisitExpr(s.Argument));
            case Expression e:
                return VisitExpr(e);
            default:
                Invalid(n, "a " + n.Kind + " cannot be an element here");
                return n;
        }
    }

    private List<Node?> VisitArguments(IReadOnlyList<Node> args)
    {
        var result = new List<Node?>(args.Count);
        foreach (Node a in args)
        {
            result.Add(VisitSpreadOrExpr(a));
        }

        return result;
    }

    private Expression VisitNew(NewExpression n)
    {
        if (n.Callee is ChainExpression { IsParenthesized: false } chain)
        {
            int pos = FirstOptionalLink(chain.Expression);
            Report("invalid-optional-new", Messages.InvalidOptionalNew, pos, pos + 2);
        }

        Expression callee = VisitExpr(n.Callee);
        List<Node?> args = VisitArguments(n.Arguments);
        var kids = new List<Node?>(args.Count + 1) { callee };
        kids.AddRange(args);
        return (Expression)FinishList(n, kids);
    }

    /// <summary>Where the first <c>?.</c> of an optional chain is, found in the text between the chain's first operand and its first link.</summary>
    private int FirstOptionalLink(Expression chain)
    {
        Expression? first = null;
        for (Expression? x = chain; x is not null;)
        {
            switch (x)
            {
                case MemberExpression m:
                    if (m.IsOptional)
                    {
                        first = m;
                    }

                    x = m.Object;
                    break;
                case CallExpression c:
                    if (c.IsOptional)
                    {
                        first = c;
                    }

                    x = c.Callee;
                    break;
                default:
                    x = null;
                    break;
            }
        }

        if (first is MemberExpression fm)
        {
            int at = FindToken(fm.Object.End, fm.Property.Start, "?.");
            return at < 0 ? fm.Start : at;
        }

        if (first is CallExpression fc)
        {
            int at = FindToken(fc.Callee.End, fc.End, "?.");
            return at < 0 ? fc.Start : at;
        }

        return chain.Start;
    }

    private AssignmentExpression VisitAssignment(AssignmentExpression a)
    {
        Node target;
        if (a.Operator == AssignOp.Assign)
        {
            target = VisitAssignTarget(a.Left, topLevel: true, forHead: false);
        }
        else if (a.Left is Expression left)
        {
            Expression t = VisitExpr(left);
            CheckSimpleTarget(t, Messages.InvalidAssignTarget, allowCall: a.Operator is not (AssignOp.AndAssign or AssignOp.OrAssign or AssignOp.CoalesceAssign));
            target = t;
        }
        else
        {
            Invalid(a.Left, "a compound assignment targets a name or a member, not a " + a.Left.Kind);
            target = a.Left;
        }

        Expression right = VisitExpr(a.Right);
        return Finish(a, target, right);
    }

    private void CheckDelete(Expression arg)
    {
        if (_strict && arg is Identifier)
        {
            Report("strict-delete", Messages.StrictDelete, arg.Start, arg.End);
        }

        // 13.5.1.1: delete of a private reference, also through an optional chain or parentheses.
        Expression inner = arg;
        if (inner is ChainExpression ch)
        {
            inner = ch.Expression;
        }

        if (inner is MemberExpression { Property: PrivateIdentifier })
        {
            Report("delete-private", Messages.DeletePrivate, arg.Start, arg.End);
        }
    }

    /// <summary>Whether an expression is a valid target of <c>++</c>, <c>--</c> or a compound assignment (ECMA-262 AssignmentTargetType is simple).</summary>
    private void CheckSimpleTarget(Expression e, string message, bool allowCall)
    {
        switch (e)
        {
            case Identifier id:
                if (_strict && id.Name is "eval" or "arguments")
                {
                    Report("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, id.Start, id.End);
                }

                break;
            case MemberExpression:
                break;
            case CallExpression when !_strict && allowCall:
                // Annex B (web compatibility): in sloppy code a call is accepted as a target and throws a ReferenceError when evaluated.
                break;
            default:
                Report("invalid-assignment-target", message, e.Start, e.End);
                break;
        }
    }

    // ---- assignment targets (patterns of expressions) ---------------------------------------

    private Node VisitAssignTarget(Node t, bool topLevel, bool forHead)
    {
        Enter(t);
        try
        {
            switch (t)
            {
                case Identifier id:
                    VisitIdentifierReference(id);
                    if (_strict && id.Name is "eval" or "arguments")
                    {
                        Report("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, id.Start, id.End);
                    }

                    return id;
                case MemberExpression m:
                    return VisitExpr(m);
                case CallExpression c when topLevel && !_strict:
                    return VisitExpr(c);
                case ArrayPattern ap:
                    return VisitArrayAssignTarget(ap);
                case ObjectPattern op:
                    return VisitObjectAssignTarget(op);
                case AssignmentPattern apt when !topLevel:
                    {
                        Node left = VisitAssignTarget(apt.Left, topLevel: false, forHead);
                        Expression right = VisitExpr(apt.Right);
                        return Finish(apt, left, right);
                    }

                case ArrayLiteral { IsParenthesized: false } or ObjectLiteral { IsParenthesized: false }:
                    Invalid(t, "the target of a destructuring assignment is an " + (t is ArrayLiteral ? "ArrayPattern" : "ObjectPattern") + ", not a " + t.Kind);
                    return t;
                case Expression e:
                    {
                        Expression visited = VisitExpr(e);
                        Report(
                            topLevel ? "invalid-assignment-target" : "invalid-destructuring-target",
                            topLevel ? (forHead ? Messages.InvalidForTarget : Messages.InvalidAssignTarget) : Messages.InvalidDestructuringTarget,
                            t.Start,
                            t.End);
                        return visited;
                    }

                default:
                    Invalid(t, "a " + t.Kind + " cannot be assigned to");
                    return t;
            }
        }
        finally
        {
            Leave();
        }
    }

    private Node VisitArrayAssignTarget(ArrayPattern ap)
    {
        var kids = new List<Node?>(ap.Elements.Count);
        for (int i = 0; i < ap.Elements.Count; i++)
        {
            Node? el = ap.Elements[i];
            if (el is null)
            {
                kids.Add(null);
            }
            else if (el is RestElement r)
            {
                if (i != ap.Elements.Count - 1)
                {
                    Report("rest-not-last", Messages.RestNotLastElement, r.Start, r.End);
                }

                Node arg = VisitAssignTarget(r.Argument, topLevel: false, forHead: false);
                if (arg is AssignmentPattern)
                {
                    Report("invalid-destructuring-target", Messages.InvalidDestructuringTarget, arg.Start, arg.End);
                }

                kids.Add(Finish(r, arg));
            }
            else
            {
                kids.Add(VisitAssignTarget(el, topLevel: false, forHead: false));
            }
        }

        return FinishList(ap, kids);
    }

    private Node VisitObjectAssignTarget(ObjectPattern op)
    {
        var kids = new List<Node?>(op.Properties.Count);
        for (int i = 0; i < op.Properties.Count; i++)
        {
            Node p = op.Properties[i];
            if (p is RestElement r)
            {
                if (i != op.Properties.Count - 1)
                {
                    Report("rest-not-last", Messages.RestNotLastElement, r.Start, r.End);
                }

                Node arg = r.Argument;
                if (arg is not (Identifier or MemberExpression))
                {
                    Report("invalid-destructuring-target", Messages.InvalidDestructuringTarget, arg.Start, arg.End);
                    kids.Add(r);
                }
                else
                {
                    kids.Add(Finish(r, VisitAssignTarget(arg, topLevel: false, forHead: false)));
                }
            }
            else if (p is Property prop)
            {
                if (prop.PropertyKind != PropertyKind.Init)
                {
                    Report("invalid-destructuring-target", Messages.InvalidDestructuringTarget, prop.Start, prop.End);
                    kids.Add(prop);
                    continue;
                }

                Node key = prop.Computed ? VisitExpr((Expression)prop.Key) : prop.Key;
                Node value = VisitAssignTarget(prop.Value, topLevel: false, forHead: false);
                kids.Add(Finish(prop, key, value));
            }
            else
            {
                Invalid(p, "an object pattern holds properties and a rest element, not a " + p.Kind);
                kids.Add(p);
            }
        }

        return FinishList(op, kids);
    }

    // ---- literals --------------------------------------------------------------------------

    private TemplateLiteral VisitTemplate(TemplateLiteral t, bool tagged)
    {
        if (!tagged)
        {
            foreach (TemplateElement q in t.Quasis)
            {
                if (q.Cooked is null)
                {
                    ReportTemplateEscape(q);
                }
            }
        }

        var kids = new List<Node?>(t.Quasis.Count + t.Expressions.Count);
        foreach (TemplateElement q in t.Quasis)
        {
            kids.Add(q);
        }

        foreach (Expression x in t.Expressions)
        {
            kids.Add(VisitExpr(x));
        }

        return (TemplateLiteral)FinishList(t, kids);
    }

    /// <summary>An untagged template whose escape is invalid: the first bad escape of the raw text, worded as the lexer words it (ECMA-262 12.9.6).</summary>
    private void ReportTemplateEscape(TemplateElement q)
    {
        string raw = q.Raw;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] != '\\' || i + 1 >= raw.Length)
            {
                continue;
            }

            char c = raw[i + 1];
            string? message = null;
            switch (c)
            {
                case 'x':
                    if (!(i + 3 < raw.Length && Uri.IsHexDigit(raw[i + 2]) && Uri.IsHexDigit(raw[i + 3])))
                    {
                        message = Messages.InvalidHexEscape;
                    }

                    break;
                case 'u':
                    message = UnicodeEscapeProblem(raw, i + 2);
                    break;
                case '0' when !(i + 2 < raw.Length && char.IsAsciiDigit(raw[i + 2])):
                    break;
                case >= '0' and <= '7':
                    message = Messages.OctalInTemplate;
                    break;
                case '8' or '9':
                    message = Messages.EightNineInTemplate;
                    break;
            }

            if (message is not null)
            {
                int at = q.Start + 1 + i;
                Report("invalid-escape", message, at, at + 2);
                return;
            }

            i++;
        }

        Report("invalid-escape", Messages.InvalidUnicodeEscape, q.Start, q.Start + 1);
    }

    private static string? UnicodeEscapeProblem(string raw, int pos)
    {
        if (pos < raw.Length && raw[pos] == '{')
        {
            int value = 0;
            int digits = 0;
            int i = pos + 1;
            while (i < raw.Length && Uri.IsHexDigit(raw[i]))
            {
                value = Math.Min((value * 16) + (raw[i] <= '9' ? raw[i] - '0' : (raw[i] | 0x20) - 'a' + 10), 0x110000);
                digits++;
                i++;
            }

            if (digits == 0 || i >= raw.Length || raw[i] != '}')
            {
                return Messages.InvalidUnicodeEscape;
            }

            return value > 0x10FFFF ? Messages.UndefinedCodePoint : null;
        }

        for (int k = 0; k < 4; k++)
        {
            if (pos + k >= raw.Length || !Uri.IsHexDigit(raw[pos + k]))
            {
                return Messages.InvalidUnicodeEscape;
            }
        }

        return null;
    }

    private void ValidateRegExp(RegExpLiteral re)
    {
        bool flagsOk = true;
        int seen = 0;
        foreach (char c in re.Flags)
        {
            int bit = c switch { 'd' => 1, 'g' => 2, 'i' => 4, 'm' => 8, 's' => 16, 'u' => 32, 'v' => 64, 'y' => 128, _ => 0 };
            if (bit == 0 || (seen & bit) != 0)
            {
                flagsOk = false;
                break;
            }

            seen |= bit;
        }

        if (flagsOk && (seen & 32) != 0 && (seen & 64) != 0)
        {
            flagsOk = false;
        }

        if (!flagsOk)
        {
            Report("invalid-regexp-flags", Messages.InvalidRegExpFlags, re.Start, re.End);
            return;
        }

        // The body starts right after the opening slash; the validator returns spans in source offsets.
        IReadOnlyList<RegExp.RegExpDiagnostic> found = RegExp.RegExpValidator.ValidateLiteral(re.Pattern, re.Flags, re.Start + 1);
        if (found is { Count: > 0 })
        {
            RegExp.RegExpDiagnostic d = found[0];
            Report("invalid-regexp", d.Message, d.Start, d.Start + Math.Max(1, d.Length));
        }
    }

    // ---- object literals -------------------------------------------------------------------

    private static bool IsProtoKey(Node key) => key is Identifier { Name: "__proto__" } or StringLiteral { Value: "__proto__" };

    private Expression VisitObjectLiteral(ObjectLiteral ol)
    {
        var kids = new List<Node?>(ol.Properties.Count);
        bool seenProto = false;
        bool protoReported = false;
        foreach (Node p in ol.Properties)
        {
            switch (p)
            {
                case Property prop:
                    kids.Add(VisitObjectProperty(prop, ref seenProto, ref protoReported));
                    break;
                case SpreadElement:
                    kids.Add(VisitSpreadOrExpr(p));
                    break;
                default:
                    Invalid(p, "an object literal holds properties and spreads, not a " + p.Kind);
                    kids.Add(p);
                    break;
            }
        }

        return (Expression)FinishList(ol, kids);
    }

    private Property VisitObjectProperty(Property p, ref bool seenProto, ref bool protoReported)
    {
        Node key = p.Computed ? VisitExpr((Expression)p.Key) : p.Key;
        Node value;
        switch (p.PropertyKind)
        {
            case PropertyKind.Init when p.Shorthand:
                if (p.Value is Identifier id)
                {
                    VisitIdentifierReference(id);
                    value = id;
                }
                else if (p.Value is AssignmentPattern { Left: Identifier lid } ap)
                {
                    // CoverInitializedName is only valid in an assignment pattern, which a tree writes as a pattern.
                    int eq = FindToken(lid.End, ap.Right.Start, "=");
                    Report("invalid-shorthand-initializer", Messages.InvalidShorthandInit, eq < 0 ? ap.Start : eq, eq < 0 ? ap.End : eq + 1);
                    VisitIdentifierReference(lid);
                    value = Finish(ap, lid, VisitExpr(ap.Right));
                }
                else
                {
                    Invalid(p.Value, "the value of a shorthand property is its name");
                    value = p.Value;
                }

                break;
            case PropertyKind.Init:
                if (p.Value is not Expression v)
                {
                    Invalid(p.Value, "a " + p.Value.Kind + " cannot be the value of a property");
                    value = p.Value;
                    break;
                }

                value = VisitExpr(v);
                if (!p.Computed && IsProtoKey(p.Key))
                {
                    if (seenProto && !protoReported)
                    {
                        protoReported = true;
                        Report("duplicate-proto", Messages.DuplicateProto, p.Key.Start, p.Key.Start + 1);
                    }

                    seenProto = true;
                }

                break;
            default:
                {
                    var f = (FunctionNode)p.Value;
                    FunctionFlavor flavor = p.PropertyKind == PropertyKind.Get ? FunctionFlavor.Getter : p.PropertyKind == PropertyKind.Set ? FunctionFlavor.Setter : FunctionFlavor.Method;
                    value = VisitFunctionCore(f, flavor);
                    break;
                }
        }

        return Finish(p, key, value);
    }
}
