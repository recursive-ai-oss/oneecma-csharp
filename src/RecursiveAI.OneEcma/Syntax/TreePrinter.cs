using System.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>
/// Writes a built tree as ECMAScript text so the parser, which owns scope analysis and every early error, can check it, and records where each node's
/// text lies so what the parser finds can be reported at the node. The text is never shown or run; it exists for that check. It prints with an explicit
/// work stack, so a tree of any depth costs no host stack. Parentheses are added only where the tree's own structure needs them (an operand of lower
/// precedence, an object literal where a statement would start, a flagged parenthesized expression); everything else is written as the tree says, so a
/// tree the grammar forbids is written as the forbidden text and fails the same way.
/// </summary>
internal sealed class TreePrinter
{
    private const int NoIn = 1;
    private const int NoSemi = 2;
    private const int MethodTail = 4;
    private const int EscapeAsync = 8;

    private struct Item
    {
        internal Node? Node;
        internal string? Text;
        internal int Prec;
        internal int Flags;
        internal int Exit;
    }

    private readonly List<Item> _stack = [];
    private readonly List<Item> _seq = [];
    private readonly List<int> _open = [];
    private readonly int _maxChars;

    internal TreePrinter(int maxChars) => _maxChars = maxChars;

    /// <summary>The text written.</summary>
    internal StringBuilder Text { get; } = new();

    /// <summary>Every node written, in the order its text starts (parents before children).</summary>
    internal List<Node> Nodes { get; } = [];

    /// <summary>Where each node's text starts in <see cref="Text"/>.</summary>
    internal List<int> Starts { get; } = [];

    /// <summary>Where each node's text ends in <see cref="Text"/>.</summary>
    internal List<int> Ends { get; } = [];

    /// <summary>The index in <see cref="Nodes"/> of the node each node's text lies in, or -1.</summary>
    internal List<int> Parents { get; } = [];

    /// <summary>Set when the text outgrew the limit; printing stops there.</summary>
    internal bool TooLarge { get; private set; }

    internal void Print(Node root)
    {
        _stack.Add(new Item { Node = root, Exit = -1 });
        while (_stack.Count > 0 && !TooLarge)
        {
            Item it = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            if (it.Text is not null)
            {
                Text.Append(it.Text);
                if (Text.Length > _maxChars)
                {
                    TooLarge = true;
                }
            }
            else if (it.Node is null)
            {
                int index = it.Exit;
                Ends[index] = Text.Length;
                _open.RemoveAt(_open.Count - 1);
            }
            else
            {
                Enter(it.Node, it.Prec, it.Flags);
            }
        }
    }

    // ---- the work list -------------------------------------------------------------------------

    private void T(string s) => _seq.Add(new Item { Text = s, Exit = -1 });

    private void N(Node n, int prec = 0, int flags = 0) => _seq.Add(new Item { Node = n, Prec = prec, Flags = flags, Exit = -1 });

    private void Join(IReadOnlyList<Node> list, string separator, int prec = 0, int flags = 0)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                T(separator);
            }

            N(list[i], prec, flags);
        }
    }

    private void Flush()
    {
        for (int i = _seq.Count - 1; i >= 0; i--)
        {
            _stack.Add(_seq[i]);
        }

        _seq.Clear();
    }

    private void Enter(Node node, int minPrec, int flags)
    {
        bool paren = node is Expression { IsParenthesized: true } || (node is Expression && Prec(node) < minPrec) || (node is BinaryExpression { Operator: BinaryOp.In } && (flags & NoIn) != 0);
        if (paren)
        {
            Text.Append('(');
            flags &= ~NoIn;
        }

        int index = Nodes.Count;
        Nodes.Add(node);
        Starts.Add(Text.Length);
        Ends.Add(Text.Length);
        Parents.Add(_open.Count > 0 ? _open[^1] : -1);
        _open.Add(index);
        _seq.Clear();
        Emit(node, flags);
        _seq.Add(new Item { Exit = index });
        if (paren)
        {
            T(")");
        }

        Flush();
    }

    // ---- precedence ----------------------------------------------------------------------------

    internal static int Prec(Node n) => n switch
    {
        SequenceExpression => 0,
        AssignmentExpression or YieldExpression => 1,
        FunctionNode { IsArrow: true } => 1,
        ConditionalExpression => 2,
        LogicalExpression l => l.Operator switch { LogicalOp.Coalesce => 3, LogicalOp.Or => 4, _ => 5 },
        BinaryExpression b => BinPrec(b.Operator),
        UnaryExpression or AwaitExpression => 15,
        UpdateExpression u => u.IsPrefix ? 15 : 16,
        ChainExpression => 16,
        CallExpression or NewExpression or MemberExpression or TaggedTemplate or ImportCall => 17,
        _ => 18,
    };

    private static int BinPrec(BinaryOp op) => op switch
    {
        BinaryOp.BitwiseOr => 6,
        BinaryOp.BitwiseXor => 7,
        BinaryOp.BitwiseAnd => 8,
        BinaryOp.Equal or BinaryOp.NotEqual or BinaryOp.StrictEqual or BinaryOp.StrictNotEqual => 9,
        BinaryOp.LessThan or BinaryOp.LessThanOrEqual or BinaryOp.GreaterThan or BinaryOp.GreaterThanOrEqual or BinaryOp.In or BinaryOp.Instanceof => 10,
        BinaryOp.ShiftLeft or BinaryOp.ShiftRight or BinaryOp.UnsignedShiftRight => 11,
        BinaryOp.Add or BinaryOp.Subtract => 12,
        BinaryOp.Multiply or BinaryOp.Divide or BinaryOp.Remainder => 13,
        _ => 14,
    };

    private static string BinText(BinaryOp op) => op switch
    {
        BinaryOp.Add => "+",
        BinaryOp.Subtract => "-",
        BinaryOp.Multiply => "*",
        BinaryOp.Divide => "/",
        BinaryOp.Remainder => "%",
        BinaryOp.Exponent => "**",
        BinaryOp.Equal => "==",
        BinaryOp.NotEqual => "!=",
        BinaryOp.StrictEqual => "===",
        BinaryOp.StrictNotEqual => "!==",
        BinaryOp.LessThan => "<",
        BinaryOp.LessThanOrEqual => "<=",
        BinaryOp.GreaterThan => ">",
        BinaryOp.GreaterThanOrEqual => ">=",
        BinaryOp.ShiftLeft => "<<",
        BinaryOp.ShiftRight => ">>",
        BinaryOp.UnsignedShiftRight => ">>>",
        BinaryOp.BitwiseAnd => "&",
        BinaryOp.BitwiseOr => "|",
        BinaryOp.BitwiseXor => "^",
        BinaryOp.In => "in",
        _ => "instanceof",
    };

    private static string AssignText(AssignOp op) => op switch
    {
        AssignOp.Assign => "=",
        AssignOp.AddAssign => "+=",
        AssignOp.SubtractAssign => "-=",
        AssignOp.MultiplyAssign => "*=",
        AssignOp.DivideAssign => "/=",
        AssignOp.RemainderAssign => "%=",
        AssignOp.ExponentAssign => "**=",
        AssignOp.ShiftLeftAssign => "<<=",
        AssignOp.ShiftRightAssign => ">>=",
        AssignOp.UnsignedShiftRightAssign => ">>>=",
        AssignOp.BitwiseAndAssign => "&=",
        AssignOp.BitwiseOrAssign => "|=",
        AssignOp.BitwiseXorAssign => "^=",
        AssignOp.AndAssign => "&&=",
        AssignOp.OrAssign => "||=",
        _ => "??=",
    };

    /// <summary>True when the first token of the expression's text would be <c>{</c>, <c>function</c> or <c>class</c> (not parenthesized by its own flag).</summary>
    private static bool StartsLikeStatement(Node n, bool braceOnly)
    {
        while (true)
        {
            switch (n)
            {
                case ObjectLiteral or ObjectPattern:
                    return true;
                case FunctionNode { IsArrow: false } or ClassNode:
                    return !braceOnly;
                case Expression { IsParenthesized: true }:
                    return false;
                case BinaryExpression b:
                    n = b.Left;
                    break;
                case LogicalExpression l:
                    n = l.Left;
                    break;
                case AssignmentExpression a:
                    n = a.Left;
                    break;
                case ConditionalExpression c:
                    n = c.Test;
                    break;
                case CallExpression c:
                    n = c.Callee;
                    break;
                case MemberExpression m:
                    n = m.Object;
                    break;
                case TaggedTemplate t:
                    n = t.Tag;
                    break;
                case UpdateExpression { IsPrefix: false } u:
                    n = u.Argument;
                    break;
                case SequenceExpression s when s.Expressions.Count > 0:
                    n = s.Expressions[0];
                    break;
                case ChainExpression ch:
                    n = ch.Expression;
                    break;
                default:
                    return false;
            }
        }
    }

    /// <summary>For the callee of <c>new</c>: true when a call (which would swallow the argument list) lies on its member spine.</summary>
    private static bool NewCalleeNeedsParens(Node n)
    {
        while (true)
        {
            switch (n)
            {
                case CallExpression or ImportCall or ChainExpression:
                    return true;
                case MemberExpression m:
                    n = m.Object;
                    break;
                case TaggedTemplate t:
                    n = t.Tag;
                    break;
                default:
                    return false;
            }
        }
    }

    // ---- emission -------------------------------------------------------------------------------

    private void Emit(Node node, int flags)
    {
        switch (node)
        {
            case Identifier id:
                // `for (async of x)` is forbidden by lookahead on the token, not by the tree; an escaped name is the same identifier without the ambiguity.
                T((flags & EscapeAsync) != 0 && id.Name == "async" ? "\\u0061sync" : id.Name);
                break;
            case PrivateIdentifier p:
                T("#" + p.Name);
                break;
            case NumberLiteral n:
                // A literal too large for a double reads as Infinity (ECMA-262 12.9.3); the name Infinity would be an identifier.
                T(double.IsPositiveInfinity(n.Value) ? "1e999" : Ops.NumberToStr(n.Value));
                break;
            case BigIntLiteral b:
                T(b.Value.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + "n");
                break;
            case StringLiteral s:
                T(Quote(s.Value));
                break;
            case BooleanLiteral b:
                T(b.Value ? "true" : "false");
                break;
            case NullLiteral:
                T("null");
                break;
            case RegExpLiteral r:
                T("/" + r.Pattern + "/" + r.Flags);
                break;
            case TemplateElement e:
                T(e.Raw);
                break;
            case TemplateLiteral t:
                T("`");
                for (int i = 0; i < t.Quasis.Count; i++)
                {
                    N(t.Quasis[i]);
                    if (i < t.Expressions.Count)
                    {
                        T("${");
                        N(t.Expressions[i]);
                        T("}");
                    }
                }

                T("`");
                break;
            case TaggedTemplate tt:
                N(tt.Tag, 17);
                N(tt.Quasi);
                break;
            case ThisExpression:
                T("this");
                break;
            case SuperExpression:
                T("super");
                break;
            case ArrayLiteral a:
                EmitArray(a.Elements, flags);
                break;
            case ArrayPattern ap:
                EmitArray(ap.Elements, flags);
                break;
            case ObjectLiteral o:
                T("{");
                Join(o.Properties, ", ", 1, flags);
                T("}");
                break;
            case ObjectPattern op:
                T("{");
                Join(op.Properties, ", ", 1, flags);
                T("}");
                break;
            case Property p:
                EmitProperty(p, flags);
                break;
            case FunctionNode f:
                EmitFunction(f, flags);
                break;
            case ClassNode c:
                EmitClass(c, flags);
                break;
            case MethodDefinition m:
                if (m.IsStatic)
                {
                    T("static ");
                }

                EmitMethod(m.MemberKind == ClassMemberKind.Get ? "get " : m.MemberKind == ClassMemberKind.Set ? "set " : string.Empty, m.Key, m.Computed, m.Value);
                break;
            case PropertyDefinition pd:
                if (pd.IsStatic)
                {
                    T("static ");
                }

                EmitKey(pd.Key, pd.Computed);
                if (pd.Value is not null)
                {
                    T(" = ");
                    N(pd.Value, 1);
                }

                T(";");
                break;
            case StaticBlock sb:
                T("static {");
                Join(sb.Body, " ");
                T("}");
                break;
            case UnaryExpression u:
                T(u.Operator switch
                {
                    UnaryOp.Minus => "- ",
                    UnaryOp.Plus => "+ ",
                    UnaryOp.Not => "! ",
                    UnaryOp.BitwiseNot => "~ ",
                    UnaryOp.Typeof => "typeof ",
                    UnaryOp.Void => "void ",
                    _ => "delete ",
                });
                N(u.Argument, 15, flags);
                break;
            case UpdateExpression ue:
                if (ue.IsPrefix)
                {
                    T(ue.IsIncrement ? "++" : "--");
                    N(ue.Argument, 17, flags);
                }
                else
                {
                    N(ue.Argument, 17, flags);
                    T(ue.IsIncrement ? "++" : "--");
                }

                break;
            case BinaryExpression be:
                {
                    // ECMA-262 13.6: the base of ** is an UpdateExpression, so an unparenthesized unary operand is left as written (and refused), not repaired.
                    int p = BinPrec(be.Operator);
                    bool right = be.Operator == BinaryOp.Exponent;
                    N(be.Left, right ? 15 : p, flags);
                    T(" " + BinText(be.Operator) + " ");
                    N(be.Right, right ? p : p + 1, flags);
                    break;
                }

            case LogicalExpression le:
                {
                    // ECMA-262 13.13: ?? does not mix with || or && without parentheses; a mix the tree does not flag is left as written (and refused).
                    if (le.Operator == LogicalOp.Coalesce)
                    {
                        N(le.Left, 3, flags);
                        T(" ?? ");
                        N(le.Right, 4, flags);
                    }
                    else
                    {
                        int p = le.Operator == LogicalOp.Or ? 4 : 5;
                        N(le.Left, le.Left is LogicalExpression { Operator: LogicalOp.Coalesce } ? 3 : p, flags);
                        T(le.Operator == LogicalOp.Or ? " || " : " && ");
                        N(le.Right, le.Right is LogicalExpression { Operator: LogicalOp.Coalesce } ? 3 : p + 1, flags);
                    }

                    break;
                }

            case AssignmentExpression ae:
                N(ae.Left, 17, flags);
                T(" " + AssignText(ae.Operator) + " ");
                N(ae.Right, 1, flags);
                break;
            case ConditionalExpression ce:
                N(ce.Test, 3, flags);
                T(" ? ");
                N(ce.Consequent, 1);
                T(" : ");
                N(ce.Alternate, 1, flags);
                break;
            case CallExpression call:
                N(call.Callee, 17, flags);
                T(call.IsOptional ? "?.(" : "(");
                Join(call.Arguments, ", ", 1);
                T(")");
                break;
            case NewExpression ne:
                T("new ");
                N(ne.Callee, NewCalleeNeedsParens(ne.Callee) ? 99 : 17, flags);
                T("(");
                Join(ne.Arguments, ", ", 1);
                T(")");
                break;
            case MemberExpression me:
                N(me.Object, !me.Computed && me.Object is NumberLiteral ? 99 : 17, flags);
                if (me.Computed)
                {
                    T(me.IsOptional ? "?.[" : "[");
                    N(me.Property);
                    T("]");
                }
                else
                {
                    T(me.IsOptional ? "?." : ".");
                    N(me.Property);
                }

                break;
            case ChainExpression ch:
                N(ch.Expression, 0, flags);
                break;
            case SequenceExpression se:
                Join(se.Expressions, ", ", 1, flags);
                break;
            case SpreadElement sp:
                T("...");
                N(sp.Argument, 1, flags);
                break;
            case YieldExpression y:
                T(y.IsDelegate ? "yield*" : "yield");
                if (y.Argument is not null)
                {
                    T(" ");
                    N(y.Argument, 1, flags);
                }

                break;
            case AwaitExpression aw:
                T("await ");
                N(aw.Argument, 15, flags);
                break;
            case MetaProperty mp:
                T(mp.Meta + "." + mp.Property);
                break;
            case ImportCall ic:
                T("import(");
                N(ic.Source, 1);
                if (ic.Options is not null)
                {
                    T(", ");
                    N(ic.Options, 1);
                }

                T(")");
                break;
            case AssignmentPattern ap2:
                N(ap2.Left, 17, flags);
                T(" = ");
                N(ap2.Right, 1, flags);
                break;
            case RestElement re:
                T("...");
                N(re.Argument, 17, flags);
                break;
            case ErrorExpression:
            case ErrorStatement:
                T("@@error@@");
                break;
            default:
                EmitStatement(node, flags);
                break;
        }

    }

    private void EmitArray(IReadOnlyList<Node?> elements, int flags)
    {
        T("[");
        for (int i = 0; i < elements.Count; i++)
        {
            if (i > 0)
            {
                T(", ");
            }

            if (elements[i] is { } e)
            {
                N(e, 1, flags);
            }
        }

        if (elements.Count > 0 && elements[^1] is null)
        {
            T(",");
        }

        T("]");
    }

    private void EmitKey(Node key, bool computed)
    {
        if (computed)
        {
            T("[");
            N(key, 1);
            T("]");
        }
        else
        {
            N(key);
        }
    }

    private void EmitProperty(Property p, int flags)
    {
        switch (p.PropertyKind)
        {
            case PropertyKind.Init:
                if (p.Shorthand)
                {
                    N(p.Value, 1, flags);
                }
                else
                {
                    EmitKey(p.Key, p.Computed);
                    T(": ");
                    N(p.Value, 1, flags);
                }

                break;
            default:
                if (p.Value is FunctionNode f)
                {
                    EmitMethod(p.PropertyKind == PropertyKind.Get ? "get " : p.PropertyKind == PropertyKind.Set ? "set " : string.Empty, p.Key, p.Computed, f);
                }
                else
                {
                    // Not a function: written as a plain property, which the shape check then refuses.
                    EmitKey(p.Key, p.Computed);
                    T(": ");
                    N(p.Value, 1, flags);
                }

                break;
        }
    }

    /// <summary>A method, accessor or constructor: modifiers, key, parameters, body. The function node is the one place the text for them lies.</summary>
    private void EmitMethod(string accessor, Node key, bool computed, FunctionNode f)
    {
        T(accessor);
        if (f.IsAsync)
        {
            T("async ");
        }

        if (f.IsGenerator)
        {
            T("*");
        }

        EmitKey(key, computed);
        N(f, 0, MethodTail);
    }

    private void EmitFunction(FunctionNode f, int flags)
    {
        if ((flags & MethodTail) != 0)
        {
            // A method's modifiers and key were written by the member; its own text is the parameters and the body.
            EmitParams(f);
            T(" ");
            N(f.Body);
            return;
        }

        if (f.IsArrow)
        {
            if (f.IsAsync)
            {
                T("async ");
            }

            EmitParams(f);
            T(" => ");
            if (f.Body is BlockStatement)
            {
                N(f.Body);
            }
            else
            {
                N(f.Body, StartsLikeStatement(f.Body, true) ? 99 : 1, flags);
            }

            return;
        }

        if (f.IsAsync)
        {
            T("async ");
        }

        T(f.IsGenerator ? "function*" : "function");
        if (f.Id is not null)
        {
            T(" ");
            N(f.Id);
        }

        EmitParams(f);
        T(" ");
        N(f.Body);
    }

    private void EmitParams(FunctionNode f)
    {
        T("(");
        Join(f.Params, ", ", 1);
        T(")");
    }

    private void EmitClass(ClassNode c, int flags)
    {
        T("class");
        if (c.Id is not null)
        {
            T(" ");
            N(c.Id);
        }

        if (c.SuperClass is not null)
        {
            T(" extends ");
            N(c.SuperClass, 17, flags);
        }

        T(" {");
        Join(c.Members, " ");
        T("}");
    }

    private void EmitStatement(Node node, int flags)
    {
        switch (node)
        {
            case Program p:
                Join(p.Body, " ");
                break;
            case ExpressionStatement es:
                if (es.Directive is not null)
                {
                    // A directive is written from its raw text; its string node has no text of its own to map.
                    T(DirectiveQuote(es.Directive));
                }
                else
                {
                    // A string statement that is not a directive is written in parentheses, or it would become one (and "use strict" would take effect).
                    N(es.Expression, es.Expression is StringLiteral || StartsLikeStatement(es.Expression, false) ? 99 : 0);
                }

                T(";");
                break;
            case BlockStatement b:
                T("{");
                Join(b.Body, " ");
                T("}");
                break;
            case EmptyStatement:
                T(";");
                break;
            case VariableDeclaration vd:
                T(vd.DeclarationKind switch { VarKind.Var => "var ", VarKind.Let => "let ", VarKind.Const => "const ", VarKind.Using => "using ", _ => "await using " });
                Join(vd.Declarations, ", ", 0, flags);
                if ((flags & NoSemi) == 0)
                {
                    T(";");
                }

                break;
            case VariableDeclarator d:
                N(d.Id, 17, flags);
                if (d.Init is not null)
                {
                    T(" = ");
                    N(d.Init, 1, flags);
                }

                break;
            case IfStatement s:
                T("if (");
                N(s.Test);
                T(") ");
                N(s.Consequent);
                if (s.Alternate is not null)
                {
                    T(" else ");
                    N(s.Alternate);
                }

                break;
            case ForStatement f:
                T("for (");
                if (f.Init is VariableDeclaration)
                {
                    N(f.Init, 0, NoIn | NoSemi);
                }
                else if (f.Init is not null)
                {
                    N(f.Init, 0, NoIn);
                }

                T("; ");
                if (f.Test is not null)
                {
                    N(f.Test);
                }

                T("; ");
                if (f.Update is not null)
                {
                    N(f.Update);
                }

                T(") ");
                N(f.Body);
                break;
            case ForInStatement fi:
                T("for (");
                N(fi.Left, 0, NoIn | NoSemi);
                T(" in ");
                N(fi.Right);
                T(") ");
                N(fi.Body);
                break;
            case ForOfStatement fo:
                T(fo.IsAwait ? "for await (" : "for (");
                N(fo.Left, 0, NoIn | NoSemi | EscapeAsync);
                T(" of ");
                N(fo.Right, 1);
                T(") ");
                N(fo.Body);
                break;
            case WhileStatement w:
                T("while (");
                N(w.Test);
                T(") ");
                N(w.Body);
                break;
            case DoWhileStatement dw:
                T("do ");
                N(dw.Body);
                T(" while (");
                N(dw.Test);
                T(");");
                break;
            case ReturnStatement r:
                T("return");
                if (r.Argument is not null)
                {
                    T(" ");
                    N(r.Argument);
                }

                T(";");
                break;
            case BreakStatement br:
                T("break");
                if (br.Label is not null)
                {
                    T(" ");
                    N(br.Label);
                }

                T(";");
                break;
            case ContinueStatement co:
                T("continue");
                if (co.Label is not null)
                {
                    T(" ");
                    N(co.Label);
                }

                T(";");
                break;
            case ThrowStatement th:
                T("throw ");
                N(th.Argument);
                T(";");
                break;
            case TryStatement tr:
                T("try ");
                N(tr.Block);
                if (tr.Handler is not null)
                {
                    T(" ");
                    N(tr.Handler);
                }

                if (tr.Finalizer is not null)
                {
                    T(" finally ");
                    N(tr.Finalizer);
                }

                break;
            case CatchClause cc:
                T("catch ");
                if (cc.Param is not null)
                {
                    T("(");
                    N(cc.Param, 17);
                    T(") ");
                }

                N(cc.Body);
                break;
            case SwitchStatement sw:
                T("switch (");
                N(sw.Discriminant);
                T(") {");
                Join(sw.Cases, " ");
                T("}");
                break;
            case SwitchCase sc:
                if (sc.Test is not null)
                {
                    T("case ");
                    N(sc.Test);
                    T(":");
                }
                else
                {
                    T("default:");
                }

                foreach (Node s in sc.Consequent.Iter())
                {
                    T(" ");
                    N(s);
                }

                break;
            case LabeledStatement l:
                N(l.Label);
                T(": ");
                N(l.Body);
                break;
            case WithStatement ws:
                T("with (");
                N(ws.Object);
                T(") ");
                N(ws.Body);
                break;
            case DebuggerStatement:
                T("debugger;");
                break;
            case FunctionDeclaration fd:
                N(fd.Function);
                break;
            case ClassDeclaration cd:
                N(cd.Class);
                break;
            case ImportDeclaration imp:
                EmitImport(imp);
                break;
            case ImportSpecifier isp:
                if (isp.SpecifierKind == ImportSpecifierKind.Namespace)
                {
                    T("* as ");
                    N(isp.Local);
                }
                else if (isp.SpecifierKind == ImportSpecifierKind.Named && isp.Imported is not null)
                {
                    N(isp.Imported);
                    T(" as ");
                    N(isp.Local);
                }
                else
                {
                    N(isp.Local);
                }

                break;
            case ImportAttribute ia:
                N(ia.Key);
                T(": ");
                N(ia.Value);
                break;
            case ExportNamedDeclaration en:
                T("export ");
                if (en.Declaration is not null)
                {
                    N(en.Declaration);
                }
                else
                {
                    T("{");
                    Join(en.Specifiers, ", ");
                    T("}");
                    if (en.Source is not null)
                    {
                        T(" from ");
                        N(en.Source);
                        EmitAttributes(en.Attributes);
                    }

                    T(";");
                }

                break;
            case ExportSpecifier ex:
                N(ex.Local);
                T(" as ");
                N(ex.Exported);
                break;
            case ExportDefaultDeclaration ed:
                T("export default ");
                if (ed.Declaration is FunctionDeclaration or ClassDeclaration)
                {
                    N(ed.Declaration);
                }
                else
                {
                    N(ed.Declaration, StartsLikeStatement(ed.Declaration, false) ? 99 : 1);
                    T(";");
                }

                break;
            case ExportAllDeclaration ea:
                T("export *");
                if (ea.Exported is not null)
                {
                    T(" as ");
                    N(ea.Exported);
                }

                T(" from ");
                N(ea.Source);
                EmitAttributes(ea.Attributes);
                T(";");
                break;
            default:
                T("@@unknown@@");
                break;
        }
    }

    private void EmitAttributes(IReadOnlyList<ImportAttribute> attributes)
    {
        if (attributes.Count == 0)
        {
            return;
        }

        T(" with {");
        for (int i = 0; i < attributes.Count; i++)
        {
            if (i > 0)
            {
                T(", ");
            }

            ImportAttribute a = attributes[i];
            N(a);
        }

        T("}");
    }

    private void EmitImport(ImportDeclaration imp)
    {
        T("import ");
        ImportSpecifier? def = null;
        ImportSpecifier? ns = null;
        var named = new List<ImportSpecifier>();
        foreach (ImportSpecifier s in imp.Specifiers.Iter())
        {
            if (s.SpecifierKind == ImportSpecifierKind.Default && def is null)
            {
                def = s;
            }
            else if (s.SpecifierKind == ImportSpecifierKind.Namespace && ns is null)
            {
                ns = s;
            }
            else
            {
                named.Add(s);
            }
        }

        bool any = false;
        if (def is not null)
        {
            N(def);
            any = true;
        }

        if (ns is not null)
        {
            if (any)
            {
                T(", ");
            }

            N(ns);
            any = true;
        }

        if (named.Count > 0)
        {
            if (any)
            {
                T(", ");
            }

            T("{");
            Join(named.ToArray(), ", ");
            T("}");
            any = true;
        }

        if (any)
        {
            T(" from ");
        }

        N(imp.Source);
        EmitAttributes(imp.Attributes);
        T(";");
    }

    // ---- literals --------------------------------------------------------------------------------

    internal static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"' || c == '\\')
            {
                sb.Append('\\').Append(c);
            }
            else if (c < ' ' || c == '\u2028' || c == '\u2029' || c == '\u007f')
            {
                Hex(sb, c);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(c).Append(s[++i]);
            }
            else if (char.IsSurrogate(c))
            {
                Hex(sb, c);
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.Append('"').ToString();
    }

    private static void Hex(StringBuilder sb, char c)
    {
        const string digits = "0123456789abcdef";
        sb.Append("\\u").Append(digits[(c >> 12) & 15]).Append(digits[(c >> 8) & 15]).Append(digits[(c >> 4) & 15]).Append(digits[c & 15]);
    }

    /// <summary>Quotes a directive's raw text with whichever quote it does not contain bare; the raw text itself is kept, since a directive's text is its source text.</summary>
    internal static string DirectiveQuote(string raw)
    {
        char q = HasBare(raw, '\'') ? '"' : '\'';
        return q + raw + q;
    }

    /// <summary>True when the raw directive text contains the quote character not preceded by a backslash escape.</summary>
    internal static bool HasBare(string raw, char quote)
    {
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\')
            {
                i++;
            }
            else if (raw[i] == quote)
            {
                return true;
            }
        }

        return false;
    }
}
