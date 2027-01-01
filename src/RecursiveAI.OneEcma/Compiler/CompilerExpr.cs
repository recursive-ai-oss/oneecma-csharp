using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Syntax;
using System.Text;

namespace RecursiveAI.OneEcma;

internal sealed partial class Compiler
{
    private string? _nameHint;
    private JumpLabel? _chainEnd;

    private static bool IsAnonymousFunctionDefinition(Node n) => n switch
    {
        FunctionNode f => f.Id is null,
        ClassNode c => c.Id is null,
        _ => false,
    };

    /// <summary>NamedEvaluation (ECMA-262 8.4.5): an anonymous function or class gets the name of the binding or property it is assigned to.</summary>
    private void ExprNamed(Node e, string name)
    {
        if (IsAnonymousFunctionDefinition(e))
        {
            _nameHint = name;
        }

        Expr(e);
        _nameHint = null;
    }

    /// <summary>13.15.2 step 1.c: the anonymous function takes the target's name only when the target is an IdentifierRef, which a parenthesized identifier is not.</summary>
    private void ExprNamedUnlessParenthesized(Node e, Identifier target)
    {
        if (target.IsParenthesized)
        {
            Expr(e);
        }
        else
        {
            ExprNamed(e, target.Name);
        }
    }

    /// <summary>13.3.7.1 SuperProperty : super [ Expression ]: the this binding is read (and may throw) before the key expression runs.</summary>
    private void SuperKeyExpr(MemberExpression sm)
    {
        Emit(Op.LoadThis);
        Emit(Op.Pop);
        Expr(sm.Property);
        // 13.3.7.1 steps 5-7: the super base is captured now; ToPropertyKey runs later (GetValue / PutValue).
        Emit(Op.SuperRefElem);
    }

    private void ExprDiscard(Node n)
    {
        int s = _f.CurS;
        int e = _f.CurE;
        SetSpan(n);
        switch (n)
        {
            case AssignmentExpression a:
                Assign(a, true);
                break;
            case UpdateExpression u:
                Update(u, true);
                break;
            case SequenceExpression sq:
                EnsureStack(); // parenthesized sequences nest without passing through Expr
                foreach (Expression x in sq.Expressions.Iter())
                {
                    ExprDiscard(x);
                }

                break;
            default:
                Expr(n);
                Emit(Op.Pop);
                break;
        }

        SetSpan(s, e);
    }

    /// <summary>Compiles an expression, leaving exactly one value on the operand stack.</summary>
    private void Expr(Node n)
    {
        EnsureStack();
        int s = _f.CurS;
        int e = _f.CurE;
        SetSpan(n);
        ExprCore(n);
        SetSpan(s, e);
    }

    /// <summary>
    /// Compiling recurses over the syntax tree. Source can nest far deeper than the host stack allows, so start again on a larger
    /// stack, and on that one stop with the same catchable RangeError a script gets for runaway recursion instead of overflowing.
    /// </summary>
    private static void EnsureStack()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            if (DeepStack.CanSwitch)
            {
                throw new DeepStack.Needed();
            }

            Agent.NoteSourceTooDeepForThread();
            throw Errors.Range("Maximum call stack size exceeded");
        }
    }

    private void ExprCore(Node n)
    {
        switch (n)
        {
            case NumberLiteral nl:
                PushNumber(nl.Value);
                break;
            case StringLiteral sl:
                PushString(sl.Value);
                break;
            case BooleanLiteral bl:
                Emit(bl.Value ? Op.PushTrue : Op.PushFalse);
                break;
            case NullLiteral:
                Emit(Op.PushNull);
                break;
            case BigIntLiteral bi:
                Emit(Op.PushConst, AddConst(JsValue.FromBigInt(bi.Value)));
                break;
            case RegExpLiteral re:
                _f.HasLiterals = true;
                Emit(Op.NewRegExp, NameConst(re.Pattern), NameConst(re.Flags));
                break;
            case Identifier id:
                LoadIdent(id.Name);
                break;
            case ThisExpression:
                Emit(Op.LoadThis);
                break;
            case TemplateLiteral tl:
                Template(tl);
                break;
            case TaggedTemplate tt:
                TaggedTemplateExpr(tt);
                break;
            case ArrayLiteral al:
                ArrayLit(al);
                break;
            case ObjectLiteral ol:
                ObjectLit(ol);
                break;
            case FunctionNode fn:
                FunctionExpr(fn);
                break;
            case ClassNode cn:
                ClassExpr(cn);
                break;
            case UnaryExpression u:
                Unary(u);
                break;
            case UpdateExpression up:
                Update(up, false);
                break;
            case BinaryExpression b:
                Binary(b);
                break;
            case LogicalExpression l:
                Logical(l);
                break;
            case AssignmentExpression a:
                Assign(a, false);
                break;
            case ConditionalExpression c:
                {
                    JumpLabel alt = NewLabel();
                    JumpLabel end = NewLabel();
                    Expr(c.Test);
                    Jump(Op.JmpIfFalse, alt);
                    Expr(c.Consequent);
                    Jump(Op.Jmp, end);
                    _f.Depth--;
                    Mark(alt);
                    Expr(c.Alternate);
                    Mark(end);
                    break;
                }

            case CallExpression call:
                CallExpr(call);
                break;
            case NewExpression ne:
                NewExpr(ne);
                break;
            case MemberExpression m:
                Member(m);
                break;
            case ChainExpression ch:
                {
                    JumpLabel saved = _chainEnd!;
                    JumpLabel end = NewLabel();
                    _chainEnd = end;
                    Expr(ch.Expression);
                    Mark(end);
                    _chainEnd = saved;
                    break;
                }

            case SequenceExpression sq:
                for (int i = 0; i < sq.Expressions.Count; i++)
                {
                    if (i < sq.Expressions.Count - 1)
                    {
                        ExprDiscard(sq.Expressions[i]);
                    }
                    else
                    {
                        Expr(sq.Expressions[i]);
                    }
                }

                break;
            case YieldExpression y:
                YieldExpr(y);
                break;
            case AwaitExpression aw:
                Expr(aw.Argument);
                Emit(Op.Await);
                _f.HasAwait = true;
                break;
            case MetaProperty mp:
                if (mp.Meta == "new")
                {
                    Emit(Op.LoadNewTarget);
                }
                else
                {
                    Emit(Op.ImportMeta);
                }

                break;
            case ImportCall ic:
                Expr(ic.Source);
                if (ic.Options is not null)
                {
                    Expr(ic.Options);
                }

                Emit(Op.ImportCallOp, ic.Options is null ? 0 : 1);
                break;
            case SuperExpression:
                throw new InvalidOperationException("bare super");
            case SpreadElement:
                throw new InvalidOperationException("spread outside list");
            default:
                throw new NotSupportedException("expression " + n.Kind);
        }
    }

    // ---- identifiers --------------------------------------------------------------------------

    private void LoadIdent(string name)
    {
        LoadIdentRaw(name);
        if (_f.LazyArguments && name == "arguments")
        {
            Emit(Op.ArgsObject);
        }
    }

    /// <summary>Loads <c>arguments</c> as it is stored: the marker while there is no object, for the readers that take it.</summary>
    private void LoadArgumentsMarker(Node n)
    {
        int s = _f.CurS;
        int e = _f.CurE;
        SetSpan(n);
        LoadIdentRaw("arguments");
        SetSpan(s, e);
    }

    private void LoadIdentRaw(string name)
    {
        // V8 reports a failed variable lookup (not defined, before initialization) at the start of the statement.
        if (_f.StmtStart >= 0)
        {
            int keep = _f.CurP;
            _f.CurP = _f.StmtStart;
            LoadIdentCore(name);
            _f.CurP = keep;
            return;
        }

        LoadIdentCore(name);
    }

    private void LoadIdentCore(string name)
    {
        Ref r = Resolve(name);
        switch (r.Kind)
        {
            case RefKind.Local when r.Var is { } fv:
                if (r.BindingKind is ScopeInfo.KLet or ScopeInfo.KConst && (!fv.Initialized || fv.AlwaysChecked))
                {
                    NeedTdz(fv);
                    Emit(Op.LoadLocalChecked, r.Slot, NameConst(name));
                }
                else
                {
                    Emit(Op.LoadLocal, r.Slot);
                }

                break;
            case RefKind.Local:
                if (r.BindingKind == ScopeInfo.KImport)
                {
                    Emit(Op.LoadImport, r.Hops, r.Slot);
                }
                else
                {
                    Emit(r.BindingKind is ScopeInfo.KLet or ScopeInfo.KConst ? Op.LoadSlotChecked : Op.LoadSlot, r.Hops, r.Slot);
                }

                break;
            case RefKind.Global:
                if (name == "undefined")
                {
                    Emit(Op.PushUndef);
                }
                else
                {
                    Emit(Op.LoadGlobal, NameConst(name), NewCache());
                }

                break;
            default:
                Emit(Op.LoadDyn, NameConst(name));
                break;
        }
    }

    /// <summary>Stores the value on top of the stack (popping it) into the binding named <paramref name="name"/> (PutValue / SetMutableBinding).</summary>
    private void StoreIdent(string name)
    {
        Ref r = Resolve(name);
        switch (r.Kind)
        {
            case RefKind.Local when r.Var is { } fv:
                switch (r.BindingKind)
                {
                    case ScopeInfo.KConst:
                        NeedTdz(fv);
                        Emit(Op.ThrowConstAssignLocal, r.Slot, NameConst(name));
                        Emit(Op.Pop);
                        break;
                    case ScopeInfo.KLet when !fv.Initialized || fv.AlwaysChecked:
                        NeedTdz(fv);
                        Emit(Op.StoreLocalChecked, r.Slot, NameConst(name));
                        break;
                    default:
                        Emit(Op.StoreLocal, r.Slot);
                        break;
                }

                break;
            case RefKind.Local:
                switch (r.BindingKind)
                {
                    case ScopeInfo.KConst:
                    case ScopeInfo.KImport:
                        Emit(Op.ThrowConstAssign, r.Hops, r.Slot);
                        Emit(Op.Pop);
                        break;
                    case ScopeInfo.KFuncName:
                        if (_f.Strict)
                        {
                            Emit(Op.ThrowConstAssign, r.Hops, r.Slot);
                        }

                        Emit(Op.Pop);
                        break;
                    case ScopeInfo.KLet:
                        Emit(Op.StoreSlotChecked, r.Hops, r.Slot);
                        break;
                    default:
                        Emit(Op.StoreSlot, r.Hops, r.Slot);
                        break;
                }

                break;
            case RefKind.Global:
                Emit(Op.StoreGlobal, NameConst(name), (NewCache() << 1) | (_f.Strict ? 1 : 0));
                break;
            default:
                Emit(Op.StoreDyn, NameConst(name), _f.Strict ? 1 : 0);
                break;
        }
    }

    /// <summary>InitializeReferencedBinding for let/const/class/parameter bindings (no TDZ or const check).</summary>
    private void InitIdent(string name)
    {
        Ref r = Resolve(name);
        switch (r.Kind)
        {
            case RefKind.Local when r.Var is { } fv:
                Emit(Op.StoreLocal, r.Slot);
                fv.Initialized = true;
                break;
            case RefKind.Local:
                Emit(Op.InitSlot, r.Hops, r.Slot);
                break;
            case RefKind.Global:
                Emit(Op.InitGlobalLexical, NameConst(name));
                break;
            default:
                Emit(Op.InitDyn, NameConst(name));
                break;
        }
    }

    // ---- operators ----------------------------------------------------------------------------

    private static Op BinOp(BinaryOp op) => op switch
    {
        BinaryOp.Add => Op.Add,
        BinaryOp.Subtract => Op.Sub,
        BinaryOp.Multiply => Op.Mul,
        BinaryOp.Divide => Op.Div,
        BinaryOp.Remainder => Op.Mod,
        BinaryOp.Exponent => Op.Exp,
        BinaryOp.Equal => Op.Eq,
        BinaryOp.NotEqual => Op.Ne,
        BinaryOp.StrictEqual => Op.StrictEq,
        BinaryOp.StrictNotEqual => Op.StrictNe,
        BinaryOp.LessThan => Op.Lt,
        BinaryOp.LessThanOrEqual => Op.Le,
        BinaryOp.GreaterThan => Op.Gt,
        BinaryOp.GreaterThanOrEqual => Op.Ge,
        BinaryOp.ShiftLeft => Op.Shl,
        BinaryOp.ShiftRight => Op.Shr,
        BinaryOp.UnsignedShiftRight => Op.UShr,
        BinaryOp.BitwiseAnd => Op.BitAnd,
        BinaryOp.BitwiseOr => Op.BitOr,
        BinaryOp.BitwiseXor => Op.BitXor,
        BinaryOp.In => Op.In,
        _ => Op.InstanceOf,
    };

    private static BinaryOp? CompoundOp(AssignOp op) => op switch
    {
        AssignOp.AddAssign => BinaryOp.Add,
        AssignOp.SubtractAssign => BinaryOp.Subtract,
        AssignOp.MultiplyAssign => BinaryOp.Multiply,
        AssignOp.DivideAssign => BinaryOp.Divide,
        AssignOp.RemainderAssign => BinaryOp.Remainder,
        AssignOp.ExponentAssign => BinaryOp.Exponent,
        AssignOp.ShiftLeftAssign => BinaryOp.ShiftLeft,
        AssignOp.ShiftRightAssign => BinaryOp.ShiftRight,
        AssignOp.UnsignedShiftRightAssign => BinaryOp.UnsignedShiftRight,
        AssignOp.BitwiseAndAssign => BinaryOp.BitwiseAnd,
        AssignOp.BitwiseOrAssign => BinaryOp.BitwiseOr,
        AssignOp.BitwiseXorAssign => BinaryOp.BitwiseXor,
        _ => null,
    };

    private void Binary(BinaryExpression b)
    {
        if (b.Operator == BinaryOp.In && b.Left is PrivateIdentifier pi)
        {
            LoadPrivateName(pi.Name);
            Expr(b.Right);
            Emit(Op.PrivateIn);
            return;
        }

        // Left-nested chains (a+b+c+...) can be 100,000 deep: walk the spine with a loop.
        Stack<BinaryExpression> spine = _binarySpine ??= new();
        int floor = spine.Count;
        Node cur = b;
        while (cur is BinaryExpression bx && !(bx.Operator == BinaryOp.In && bx.Left is PrivateIdentifier))
        {
            spine.Push(bx);
            cur = bx.Left;
        }

        Expr(cur);
        while (spine.Count > floor)
        {
            BinaryExpression x = spine.Pop();
            Expr(x.Right);
            int s = _f.CurS;
            int e = _f.CurE;
            SetSpan(x);
            _f.CurP = OperatorPos(x.Left.End);
            Emit(BinOp(x.Operator));
            SetSpan(s, e);
        }
    }

    private void Logical(LogicalExpression l, bool tail = false)
    {
        // Left-nested chains (a || b || c ...) can be 100,000 deep: walk the spine with a loop.
        Stack<LogicalExpression> spine = _logicalSpine ??= new();
        int floor = spine.Count;
        Node cur = l;
        while (cur is LogicalExpression lx)
        {
            spine.Push(lx);
            cur = lx.Left;
        }

        Expr(cur);
        while (spine.Count > floor)
        {
            LogicalExpression x = spine.Pop();
            JumpLabel end = NewLabel();
            switch (x.Operator)
            {
                case LogicalOp.And:
                    Jump(Op.JmpIfFalseKeep, end);
                    break;
                case LogicalOp.Or:
                    Jump(Op.JmpIfTrueKeep, end);
                    break;
                default:
                    Jump(Op.JmpIfNotNullishKeep, end);
                    break;
            }

            if (tail && spine.Count == floor)
            {
                ExprTail(x.Right);
            }
            else
            {
                Expr(x.Right);
            }

            Mark(end);
        }
    }

    /// <summary>
    /// ECMA-262 15.10 tail position calls: in strict code a call in tail position reuses the caller's frame. Only
    /// plain functions qualify (not constructors, generators or async functions) and only outside try blocks and
    /// iterator loops, where the frame still has cleanup to do.
    /// </summary>
    private bool CanTailCall()
    {
        if (!_tailCalls)
        {
            return false;
        }

        if (!_f.Strict || _f.IsAsync || _f.IsGenerator || _f.Kind is not (FunctionKind.Normal or FunctionKind.Arrow or FunctionKind.Method or FunctionKind.Getter or FunctionKind.Setter))
        {
            return false;
        }

        foreach (Control c in _f.Controls)
        {
            if (c.Kind is Control.K.Try or Control.K.IterLoop)
            {
                return false;
            }
        }

        return true;
    }

    private bool _tailCall;

    /// <summary>Compiles an expression whose value is returned directly, turning calls in tail position into tail calls.</summary>
    private void ExprTail(Node n)
    {
        EnsureStack(); // conditional and logical tails recurse without passing through Expr
        if (!CanTailCall())
        {
            Expr(n);
            return;
        }

        switch (n)
        {
            case CallExpression call when !call.IsOptional && call.Callee is not (SuperExpression or ChainExpression) && !HasSpread(call.Arguments):
                {
                    int s = _f.CurS;
                    int e = _f.CurE;
                    SetSpan(n);
                    _tailCall = true;
                    CallExpr(call);
                    _tailCall = false;
                    SetSpan(s, e);
                    break;
                }

            case TaggedTemplate:
                {
                    int s = _f.CurS;
                    int e = _f.CurE;
                    SetSpan(n);
                    _tailCall = true;
                    Expr(n);
                    _tailCall = false;
                    SetSpan(s, e);
                    break;
                }

            case ConditionalExpression c:
                {
                    JumpLabel alt = NewLabel();
                    JumpLabel end = NewLabel();
                    Expr(c.Test);
                    Jump(Op.JmpIfFalse, alt);
                    ExprTail(c.Consequent);
                    Jump(Op.Jmp, end);
                    _f.Depth--;
                    Mark(alt);
                    ExprTail(c.Alternate);
                    Mark(end);
                    break;
                }

            case SequenceExpression sq:
                for (int i = 0; i < sq.Expressions.Count - 1; i++)
                {
                    ExprDiscard(sq.Expressions[i]);
                }

                ExprTail(sq.Expressions[^1]);
                break;
            case LogicalExpression l:
                Logical(l, true);
                break;
            default:
                Expr(n);
                break;
        }
    }

    private void Unary(UnaryExpression u)
    {
        switch (u.Operator)
        {
            case UnaryOp.Typeof:
                if (u.Argument is Identifier id)
                {
                    Ref r = Resolve(id.Name);
                    if (r.Kind == RefKind.Global)
                    {
                        Emit(Op.TypeofGlobal, NameConst(id.Name));
                        return;
                    }

                    if (r.Kind == RefKind.Dynamic)
                    {
                        Emit(Op.TypeofDyn, NameConst(id.Name));
                        return;
                    }
                }

                Expr(u.Argument);
                Emit(Op.Typeof);
                return;
            case UnaryOp.Void:
                ExprDiscard(u.Argument);
                Emit(Op.PushUndef);
                return;
            case UnaryOp.Delete:
                Delete(u.Argument);
                return;
        }

        Expr(u.Argument);
        Emit(u.Operator switch { UnaryOp.Minus => Op.Neg, UnaryOp.Plus => Op.Plus, UnaryOp.Not => Op.Not, _ => Op.BitNot });
    }

    private void Delete(Expression arg)
    {
        EnsureStack();
        switch (arg)
        {
            case Identifier id:
                {
                    Ref r = Resolve(id.Name);
                    if (r.Kind == RefKind.Local)
                    {
                        Emit(Op.PushFalse);
                    }
                    else
                    {
                        Emit(Op.DeleteDyn, NameConst(id.Name), r.Kind == RefKind.Global ? 1 : 0);
                    }

                    return;
                }

            case MemberExpression { Object: SuperExpression } sm:
                // 13.3.7.1 step 2: GetThisBinding comes before the property expression is evaluated.
                Emit(Op.LoadThis);
                Emit(Op.Pop);
                if (sm.Computed)
                {
                    ExprDiscard(sm.Property);
                }

                Emit(Op.ThrowError, 1, NameConst("Unsupported reference to 'super'"));
                Emit(Op.PushTrue);
                return;
            case MemberExpression m:
                Expr(m.Object);
                if (m.IsOptional)
                {
                    Emit(Op.JmpNullishUndef, 0);
                    PatchChain();
                }

                if (m.Computed)
                {
                    Expr(m.Property);
                    Emit(Op.DeleteElem, 0, _f.Strict ? 1 : 0);
                }
                else
                {
                    Emit(Op.DeleteProp, NameConst(((Identifier)m.Property).Name), _f.Strict ? 1 : 0);
                }

                return;
            case ChainExpression ch:
                {
                    JumpLabel saved = _chainEnd!;
                    JumpLabel end = NewLabel();
                    _chainEnd = end;
                    Delete(ch.Expression);
                    if (!end.HasFixups)
                    {
                        Mark(end);
                    }
                    else
                    {
                        // 13.5.1.2: a chain that stopped early is no reference, so delete answers true, not the chain's undefined.
                        JumpLabel done = NewLabel();
                        Jump(Op.Jmp, done);
                        Mark(end);
                        Emit(Op.Pop);
                        Emit(Op.PushTrue);
                        Mark(done);
                    }

                    _chainEnd = saved;
                    return;
                }

            default:
                ExprDiscard(arg);
                Emit(Op.PushTrue);
                return;
        }
    }

    /// <summary>Redirects the most recent optional-chain jump to the end of the chain.</summary>
    private void PatchChain()
    {
        int at = _f.Ops.Count - 1;
        _chainEnd!.AddFixup(at);
        if (_chainEnd.Pc >= 0)
        {
            Instr i = _f.Ops[at];
            i.A = _chainEnd.Pc;
            _f.Ops[at] = i;
        }
    }

    // ---- members and calls -------------------------------------------------------------------

    // The spines of the three loops below, shared by every expression of one compile: each use leaves the stack as deep as it found it,
    // so a nested expression compiled in the middle of a loop works above the entries the outer loop still has to visit.
    private Stack<BinaryExpression>? _binarySpine;
    private Stack<LogicalExpression>? _logicalSpine;
    private Stack<MemberExpression>? _memberSpine;

    private void Member(MemberExpression m)
    {
        if (m.Object is SuperExpression)
        {
            if (m.Computed)
            {
                SuperKeyExpr(m);
                Emit(Op.GetSuperElem);
            }
            else
            {
                Emit(Op.GetSuper, NameConst(((Identifier)m.Property).Name));
            }

            return;
        }

        // A chain like a.b.c.d... can be 100,000 links long: walk its spine with a loop instead of recursing.
        Stack<MemberExpression> spine = _memberSpine ??= new();
        int floor = spine.Count;
        Node cur = m;
        while (cur is MemberExpression mx && mx.Object is not SuperExpression)
        {
            spine.Push(mx);
            cur = mx.Object;
        }

        if (spine.Count > floor && TakesArgumentsMarker(spine.Peek()))
        {
            LoadArgumentsMarker(cur);
        }
        else
        {
            Expr(cur);
        }

        while (spine.Count > floor)
        {
            MemberExpression x = spine.Pop();
            if (x.IsOptional)
            {
                Emit(Op.JmpNullishUndef);
                PatchChain();
            }

            int s = _f.CurS;
            int e = _f.CurE;
            SetSpan(x.Object);
            _f.CurP = MemberPos(x);
            if (x.Property is PrivateIdentifier pi)
            {
                LoadPrivateName(pi.Name);
                Emit(Op.PrivateGet);
            }
            else if (x.Computed)
            {
                Expr(x.Property);
                SetSpan(x.Object);
                _f.CurP = MemberPos(x);
                Emit(TakesArgumentsMarker(x) ? Op.ArgsElem : Op.GetElem);
            }
            else if (TakesArgumentsMarker(x))
            {
                Emit(Op.ArgsLength);
            }
            else
            {
                Emit(Op.GetProp, NameConst(((Identifier)x.Property).Name), NewCache());
            }

            SetSpan(s, e);
        }
    }

    private void LoadPrivateName(string name)
    {
        Ref r = Resolve("#" + name);
        if (r.Kind == RefKind.Dynamic)
        {
            // Direct eval code finds the enclosing class's private names by name at run time.
            Emit(Op.LoadDyn, NameConst("#" + name));
            return;
        }

        Emit(Op.LoadSlot, r.Hops, r.Slot);
    }

    /// <summary>The text for a callee in "x is not a function" (<see cref="CalleePrinter"/>).</summary>
    private static string CalleeText(Node n) => CalleePrinter.Print(n);

    // The call or tagged template that is itself the operand of an iteration, and what its failure reads.
    private Node? _iterableCall;
    private string _iterableCallText = "";

    /// <summary>
    /// Called before compiling the operand of an iteration: when the operand is a call and its callee is not a function, the
    /// reference words the failure as one of the iteration.
    /// </summary>
    private void IterableOperand(Node operand, bool isAwait, bool delegated = false)
    {
        Node? callee = operand switch { CallExpression c => c.Callee, TaggedTemplate t => t.Tag, NewExpression n when !isAwait && !delegated => n.Callee, _ => null };
        if (callee is null)
        {
            return;
        }

        _iterableCall = operand;
        _iterableCallText = delegated ? WholeMessage + "yield* (intermediate value) is not iterable"
            : isAwait ? WholeMessage + CalleeText(operand) + " is not a function or its return value is not async iterable"
            : operand is NewExpression ? CalleePrinter.Print(callee, iteration: true)
            : WholeMessage + CalleePrinter.Print(callee, iteration: true) + NotFunctionOrIterable;
    }

    private int TextConst(Node n)
    {
        // A callee such as `orders.map` is its own source text, so the message text is cut from the source if a call ever fails, not built
        // and interned for every call site that runs fine.
        if (n is MemberExpression && IsPlainDottedChain(n) && SliceIsDottedName(n.Start, n.End))
        {
            _f.Names.Add(string.Empty);
            int index = _f.Names.Count - 1;
            List<int> lazy = _f.LazyText ??= [];
            lazy.Add(index);
            lazy.Add(n.Start);
            lazy.Add(n.End);
            return index;
        }

        return NameConst(CalleeText(n));
    }

    /// <summary>True for <c>a.b.c</c> and <c>this.b</c>: non-computed, non-optional member accesses over an identifier or <c>this</c>.</summary>
    private static bool IsPlainDottedChain(Node n)
    {
        while (n is MemberExpression { Computed: false, IsOptional: false, Property: Identifier } m)
        {
            n = m.Object;
        }

        return n is Identifier or ThisExpression;
    }

    /// <summary>True when the source between the offsets is only ASCII identifier characters and dots: no spaces, comments, parentheses or escapes, so it reads exactly as <see cref="CalleeText"/> would print it.</summary>
    private bool SliceIsDottedName(int start, int end)
    {
        string text = _source.Text;
        if (start < 0 || end > text.Length || end <= start)
        {
            return false;
        }

        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '$' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    // V8 words a failed iteration of a call's result by the callee, since either the callee or what it returned may be at fault.
    // A leading "\u0003" marks a text that is already the whole message.
    private const string WholeMessage = "\u0003";
    private const string NotFunctionOrIterable = " is not a function or its return value is not iterable";

    /// <summary>
    /// The message text for a value that cannot be iterated by <c>for-of</c>, an array spread or <c>yield*</c>: the whole message
    /// when the operand is a call (or <c>new</c>), else the operand's text for "is not iterable".
    /// </summary>
    private static string IterOperandText(Node n, bool isAwait, bool allowOptional)
    {
        switch (n)
        {
            case TaggedTemplate tt:
                return WholeMessage + CalleePrinter.Print(tt.Tag, iteration: true) + NotFunctionOrIterable;
            case CallExpression c:
                return isAwait
                    ? WholeMessage + CalleeText(c) + " is not a function or its return value is not async iterable"
                    : WholeMessage + CalleePrinter.Print(c.Callee, iteration: true) + NotFunctionOrIterable;
            case NewExpression ne:
                return WholeMessage + CalleeText(ne.Callee) + NotFunctionOrIterable;
            case ChainExpression { Expression: CallExpression oc } when !isAwait:
                return allowOptional
                    ? WholeMessage + CalleeText(oc.Callee) + " is not iterable (cannot read property Symbol(Symbol.iterator))"
                    : WholeMessage + "(intermediate value) is not iterable";
            case ChainExpression when allowOptional:
                return "\u0002";
            default:
                return CalleePrinter.Print(n, iteration: true);
        }
    }

    /// <summary>Where the reference puts the position of a failed iteration of an operand; -1 for the operand's own start.</summary>
    private int IterPosition(Node n)
    {
        // The right side of "??" and the last part of a comma expression stand for the whole. A loop, as they nest as deeply as source does.
        bool inner = false;
        while (true)
        {
            Node? next = n switch
            {
                LogicalExpression { Operator: LogicalOp.Coalesce } l => l.Right,
                SequenceExpression { Expressions: [.., var last] } => last,
                _ => null,
            };
            if (next is null)
            {
                break;
            }

            n = next;
            inner = true;
        }

        int pos = OperandPosition(n);
        return pos < 0 && inner ? n.Start : pos;
    }

    private int OperandPosition(Node n) => n switch
    {
        CallExpression c => CallPos(c.Callee),
        ChainExpression { Expression: CallExpression c } => c.IsOptional ? _source.Text.IndexOf('(', OperatorPos(c.Callee.End)) : CallPos(c.Callee),
        ChainExpression { Expression: MemberExpression m } => MemberPos(m),
        MemberExpression m => MemberPos(m),
        TaggedTemplate t => t.Quasi.Start,
        BinaryExpression { Left: Expression left } => OperatorPos(left.End),
        LogicalExpression l => OperatorPos(l.Left.End),
        AssignmentExpression a => OperatorPos(a.Left.End),
        UpdateExpression { IsPrefix: false } u => OperatorPos(u.Argument.End),
        _ => -1,
    };

    // A property is positioned at its name, but at what joins it to the object when it is computed or comes after a call or "?.".
    private int MemberPos(MemberExpression m)
    {
        if (!m.Computed && !m.IsOptional && !FollowsCall(m.Object))
        {
            return m.Property.Start;
        }

        int at = OperatorPos(m.Object.End);
        // "a?.[k]" is positioned at the bracket.
        return m.Computed && m.IsOptional && _source.Text.IndexOf('[', at) is >= 0 and var bracket ? bracket : at;
    }

    // Whether a chain of property accesses starts from an unparenthesized call or an optional access.
    private bool FollowsCall(Node n)
    {
        for (int i = 0; i < 1000 && !Parenthesized(n.End); i++)
        {
            if (n is CallExpression)
            {
                return true;
            }

            if (n is not MemberExpression m)
            {
                return false;
            }

            if (m.IsOptional)
            {
                return true;
            }

            n = m.Object;
        }

        return false;
    }

    /// <summary>Whether a parenthesis closes right after the expression ending at <paramref name="end"/>, as around <c>(a.b)</c> in <c>(a.b)()</c>.</summary>
    private bool Parenthesized(int end)
    {
        string t = _source.Text;
        int i = end;
        while (i < t.Length && char.IsWhiteSpace(t[i]))
        {
            i++;
        }

        return i < t.Length && t[i] == ')';
    }

    private void SetIterPosition(Node n)
    {
        int pos = IterPosition(n);
        if (pos >= 0)
        {
            _f.CurP = pos;
        }
    }

    private int IterConst(Node n, bool isAwait, bool allowOptional) => NameConst(IterOperandText(n, isAwait, allowOptional));

    /// <summary>True when evaluating the arguments cannot call into script: literals, functions, this and bindings that are not global.</summary>
    private bool ArgumentsRunNoCode(IReadOnlyList<Node> arguments)
    {
        foreach (Node a in arguments.Iter())
        {
            bool none = a switch
            {
                NumberLiteral or StringLiteral or BooleanLiteral or NullLiteral or BigIntLiteral or ThisExpression or FunctionNode => true,
                Identifier id => id.Name == "undefined" || Resolve(id.Name).Kind == RefKind.Local,
                _ => false,
            };
            if (!none)
            {
                return false;
            }
        }

        return true;
    }

    private void CallExpr(CallExpression call)
    {
        bool tailRequested = _tailCall;
        _tailCall = false;
        Expression callee = call.Callee;
        int textIdx = ReferenceEquals(call, _iterableCall) ? NameConst(_iterableCallText) : TextConst(callee);
        bool hasSpread = HasSpread(call.Arguments);
        bool direct = call.IsDirectEvalCandidate && callee is Identifier { Name: "eval" };

        if (callee is SuperExpression)
        {
            // ECMA-262 13.3.7.1 SuperCall: take the parent constructor, evaluate the arguments, then construct through it. Where the
            // arguments can run no code, none of them can change the parent, and taking it at the call is the same.
            bool takeFirst = !ArgumentsRunNoCode(call.Arguments);
            if (takeFirst)
            {
                Emit(Op.SuperConstructor);
            }

            if (hasSpread)
            {
                ArgsArray(call.Arguments);
                SetSpan(call);
                Emit(takeFirst ? Op.SuperCallSpreadOn : Op.SuperCallSpread);
            }
            else
            {
                foreach (Node a in call.Arguments.Iter())
                {
                    Expr(a);
                }

                SetSpan(call);
                Emit(takeFirst ? Op.SuperCallOn : Op.SuperCall, call.Arguments.Count);
            }

            return;
        }

        // Push [function, this].
        switch (callee)
        {
            case MemberExpression { Object: SuperExpression } sm:
                if (sm.Computed)
                {
                    SuperKeyExpr(sm);
                    Emit(Op.GetSuperElem);
                }
                else
                {
                    Emit(Op.GetSuper, NameConst(((Identifier)sm.Property).Name));
                }

                Emit(Op.LoadThis);
                break;
            case MemberExpression m:
                Expr(m.Object);
                if (m.IsOptional)
                {
                    Emit(Op.JmpNullishUndef);
                    PatchChain();
                }

                SetSpan(m.Object);
                _f.CurP = MemberPos(m);
                if (m.Property is PrivateIdentifier pi)
                {
                    Emit(Op.Dup);
                    LoadPrivateName(pi.Name);
                    Emit(Op.PrivateGet);
                    Emit(Op.Swap);
                }
                else if (m.Computed)
                {
                    Expr(m.Property);
                    SetSpan(m.Object);
                    _f.CurP = MemberPos(m);
                    Emit(Op.GetElemMethod);
                }
                else
                {
                    Emit(Op.GetMethod, NameConst(((Identifier)m.Property).Name), NewCache());
                }

                break;
            case Identifier id:
                {
                    Ref r = Resolve(id.Name);
                    if (r.Kind == RefKind.Dynamic)
                    {
                        Emit(Op.LoadDynCall, NameConst(id.Name));
                    }
                    else
                    {
                        LoadIdent(id.Name);
                        Emit(Op.PushUndef);
                    }

                    break;
                }

            case ChainExpression ch when ch.Expression is MemberExpression:
                {
                    // (a?.b)() keeps `a` as the this value.
                    JumpLabel saved = _chainEnd!;
                    JumpLabel end = NewLabel();
                    _chainEnd = end;
                    var inner = (MemberExpression)ch.Expression;
                    Expr(inner.Object);
                    if (inner.IsOptional)
                    {
                        Emit(Op.JmpNullishUndef);
                        PatchChain();
                    }

                    if (inner.Computed)
                    {
                        Expr(inner.Property);
                        Emit(Op.GetElemMethod);
                    }
                    else
                    {
                        Emit(Op.GetMethod, NameConst(((Identifier)inner.Property).Name), NewCache());
                    }

                    JumpLabel done = NewLabel();
                    Jump(Op.Jmp, done);
                    Mark(end);
                    Emit(Op.PushUndef);
                    _f.Depth--;
                    Mark(done);
                    _chainEnd = saved;
                    break;
                }

            default:
                Expr(callee);
                Emit(Op.PushUndef);
                break;
        }

        if (call.IsOptional)
        {
            Emit(Op.JmpNullishUndef2);
            PatchChain();
        }

        int callSpanS = callee.Start;
        int callSpanE = callee.End;
        if (hasSpread)
        {
            ArgsArray(call.Arguments, CallPos(callee));
            SetSpan(callSpanS, callSpanE);
            _f.CurP = CallPos(callee);
            // A spread eval carries the strictness of this code, which for class code is not that of the function.
            Emit(direct ? Op.CallEvalSpread : Op.CallSpread, direct && _f.Strict ? 1 : 0, textIdx);
        }
        else
        {
            bool applies = _f.LazyArguments && IsApplyOfArguments(call);
            foreach (Node a in call.Arguments.Iter())
            {
                if (applies && ReferenceEquals(a, call.Arguments[1]))
                {
                    LoadArgumentsMarker(a);
                }
                else
                {
                    Expr(a);
                }
            }

            SetSpan(callSpanS, callSpanE);
            _f.CurP = CallPos(callee);
            if (applies)
            {
                Emit(Op.ArgsForApply);
            }

            bool tail = tailRequested && !call.IsOptional;
            Emit(direct ? (tail ? Op.TailCallEval : Op.CallEval) : tail ? Op.TailCall : Op.Call, call.Arguments.Count, direct ? EvalFlags() : textIdx);
        }

        SetSpan(call);
    }

    private int EvalFlags()
    {
        // bit0 strict, bit1 new.target allowed, bit2 super property allowed, bit3 super call allowed, bit4 in field initializer
        int f = _f.Strict ? 1 : 0;
        FunctionKind k = EffectiveKind(_f);
        if (k is FunctionKind.Normal or FunctionKind.Method or FunctionKind.Getter or FunctionKind.Setter or FunctionKind.ClassConstructor or FunctionKind.DerivedConstructor or FunctionKind.FieldInit or FunctionKind.StaticBlock)
        {
            f |= 2;
        }

        if (k is FunctionKind.Method or FunctionKind.Getter or FunctionKind.Setter or FunctionKind.ClassConstructor or FunctionKind.DerivedConstructor or FunctionKind.FieldInit or FunctionKind.StaticBlock)
        {
            f |= 4;
        }

        if (k == FunctionKind.DerivedConstructor)
        {
            f |= 8;
        }

        if (k == FunctionKind.FieldInit)
        {
            f |= 16;
        }

        if (k is FunctionKind.Eval)
        {
            f |= 0; // inherits through the dynamic flags passed by the caller frame
        }

        return f;
    }

    private static bool HasSpread(IReadOnlyList<Node> args)
    {
        foreach (Node a in args.Iter())
        {
            if (a is SpreadElement)
            {
                return true;
            }
        }

        return false;
    }

    private void ArgsArray(IReadOnlyList<Node> args, int pos = -1)
    {
        Emit(Op.NewArray);
        foreach (Node a in args.Iter())
        {
            if (a is SpreadElement sp)
            {
                Expr(sp.Argument);
                SetSpan(sp.Argument);
                if (pos >= 0)
                {
                    _f.CurP = pos;
                }

                Emit(Op.ArraySpread, 1, TextConst(sp.Argument));
            }
            else
            {
                Expr(a);
                Emit(Op.ArrayPush);
            }
        }
    }

    /// <summary>Where a stack trace points for a call: the property name of a method call or the callee's name, else the opening parenthesis.</summary>
    private int CallPos(Expression callee) => callee switch
    {
        _ when Parenthesized(callee.End) => OperatorPos(callee.End),
        // A reserved word as a property name is the exception the reference makes.
        MemberExpression { Computed: false, Property: Identifier p } => IsReservedWord(p.Name) ? OperatorPos(callee.End) : p.Start,
        Identifier or SuperExpression => callee.Start,
        _ => OperatorPos(callee.End),
    };

    private static bool IsReservedWord(string name) => name is "break" or "case" or "catch" or "class" or "const" or "continue" or "debugger" or "default"
        or "delete" or "do" or "else" or "enum" or "export" or "extends" or "false" or "finally" or "for" or "function" or "if" or "import" or "in"
        or "instanceof" or "new" or "null" or "return" or "switch" or "this" or "throw" or "true" or "try" or "typeof" or "var" or "void" or "while" or "with";

    private void NewExpr(NewExpression ne)
    {
        int textIdx = ReferenceEquals(ne, _iterableCall) ? NameConst(_iterableCallText) : TextConst(ne.Callee);
        Expr(ne.Callee);
        if (HasSpread(ne.Arguments))
        {
            ArgsArray(ne.Arguments, ne.Start);
            SetSpan(ne.Callee);
            _f.CurP = ne.Start;
            Emit(Op.NewSpread, 0, textIdx);
        }
        else
        {
            foreach (Node a in ne.Arguments.Iter())
            {
                Expr(a);
            }

            SetSpan(ne.Callee);
            _f.CurP = ne.Start;
            Emit(Op.New, ne.Arguments.Count, textIdx);
        }
    }

    // ---- literals ------------------------------------------------------------------------------

    private void Template(TemplateLiteral tl)
    {
        PushString(tl.Quasis[0].Cooked ?? "");
        for (int i = 0; i < tl.Expressions.Count; i++)
        {
            Expr(tl.Expressions[i]);
            Emit(Op.ToStringOp);
            Emit(Op.TemplateConcat);
            string next = tl.Quasis[i + 1].Cooked ?? "";
            if (next.Length > 0)
            {
                PushString(next);
                Emit(Op.TemplateConcat);
            }
        }
    }

    private void TaggedTemplateExpr(TaggedTemplate tt)
    {
        bool tailRequested = _tailCall;
        _tailCall = false;
        // The tag is evaluated as a call target, so member tags keep their this value.
        switch (tt.Tag)
        {
            case MemberExpression { Object: not SuperExpression } m when m.Property is not PrivateIdentifier:
                Expr(m.Object);
                if (m.Computed)
                {
                    Expr(m.Property);
                    _f.CurP = MemberPos(m);
                    Emit(Op.GetElemMethod);
                }
                else
                {
                    _f.CurP = MemberPos(m);
                    Emit(Op.GetMethod, NameConst(((Identifier)m.Property).Name), NewCache());
                }

                break;
            default:
                Expr(tt.Tag);
                Emit(Op.PushUndef);
                break;
        }

        var cooked = new List<string?>();
        var raw = new List<string>();
        foreach (TemplateElement q in tt.Quasi.Quasis.Iter())
        {
            cooked.Add(q.Cooked);
            raw.Add(q.Raw);
        }

        Emit(Op.TemplateObject, AddTable(new TemplateSite(cooked, raw)));
        foreach (Expression x in tt.Quasi.Expressions.Iter())
        {
            Expr(x);
        }

        SetSpan(tt.Tag);
        _f.CurP = tt.Quasi.Start;
        Emit(tailRequested ? Op.TailCall : Op.Call, tt.Quasi.Expressions.Count + 1, ReferenceEquals(tt, _iterableCall) ? NameConst(_iterableCallText) : TextConst(tt.Tag));
    }

    /// <summary>A read of <c>arguments.length</c> or <c>arguments[x]</c> that needs no arguments object.</summary>
    private bool TakesArgumentsMarker(MemberExpression m) =>
        _f.LazyArguments && !m.IsOptional && m.Object is Identifier { Name: "arguments" } && (m.Computed || m.Property is Identifier { Name: "length" });

    // Set while the next array literal is one that a pattern takes from the realm's pool instead (PatternSource).
    private bool _pooledLiteral;

    private void ArrayLit(ArrayLiteral al)
    {
        bool pooled = _pooledLiteral;
        _pooledLiteral = false;
        // A literal of constants needs no instruction per element: each array reads the same store until it is written to
        // (JsArray.FromConstants). The traced compile keeps the instructions, which a report's provenance follows.
        if (_fast && !pooled && Constants(al) is { } constants)
        {
            // A frame is billed by its deepest stack: keep it as deep as an instruction per element would make it, so that the
            // bytes billed are those of the traced compile.
            _f.MaxDepth = Math.Max(_f.MaxDepth, _f.Depth + 2);
            Emit(Op.NewArray, constants.Length, AddTable(constants) + 1);
            return;
        }

        bool spread = false;
        foreach (Node? el in al.Elements.Iter())
        {
            spread |= el is SpreadElement;
        }

        Emit(Op.NewArray, spread ? 0 : al.Elements.Count);
        foreach (Node? el in al.Elements.Iter())
        {
            if (el is null)
            {
                Emit(Op.ArrayPushHole);
            }
            else if (el is SpreadElement sp)
            {
                IterableOperand(sp.Argument, isAwait: false);
                Expr(sp.Argument);
                SetSpan(sp.Argument);
                SetIterPosition(sp.Argument);
                Emit(Op.ArraySpread, 0, IterConst(sp.Argument, false, false));
            }
            else
            {
                Expr(el);
                Emit(Op.ArrayPush);
            }
        }
    }

    /// <summary>The values of a literal all of whose elements are primitive constants, else null.</summary>
    private static JsValue[]? Constants(ArrayLiteral al)
    {
        int count = al.Elements.Count;
        if (count == 0)
        {
            return null;
        }

        // Look before allocating: most literals that are not constant show it in their first element.
        foreach (Node? el in al.Elements.Iter())
        {
            if (!IsConstant(el))
            {
                return null;
            }
        }

        var values = new JsValue[count];
        int i = 0;
        foreach (Node? el in al.Elements.Iter())
        {
            values[i++] = el switch
            {
                NumberLiteral n => JsValue.FromNumber(n.Value),
                StringLiteral s => JsValue.FromString(s.Value),
                BooleanLiteral b => b.Value ? JsValue.True : JsValue.False,
                NullLiteral => JsValue.Null,
                UnaryExpression { Operator: UnaryOp.Minus, Argument: NumberLiteral n } => JsValue.FromNumber(-n.Value),
                UnaryExpression { Operator: UnaryOp.Not, Argument: NumberLiteral n } => n.Value == 0 || double.IsNaN(n.Value) ? JsValue.True : JsValue.False,
                _ => default, // void 0
            };
        }

        return values;
    }

    private static bool IsConstant(Node? node) => node is NumberLiteral or StringLiteral or BooleanLiteral or NullLiteral
        or UnaryExpression { Operator: UnaryOp.Minus or UnaryOp.Not, Argument: NumberLiteral }
        or UnaryExpression { Operator: UnaryOp.Void, Argument: NumberLiteral };

    private static string? StaticKeyName(Node key, bool computed)
    {
        if (computed)
        {
            return null;
        }

        return key switch
        {
            Identifier id => id.Name,
            StringLiteral s => s.Value,
            NumberLiteral n => Ops.NumberToStr(n.Value),
            BigIntLiteral b => b.Value.ToString(),
            _ => null,
        };
    }

    private void ObjectLit(ObjectLiteral ol)
    {
        // The operand says how many slots the literal's own keys need, so the object allocates them once.
        int keys = 0;
        foreach (Node p in ol.Properties.Iter())
        {
            if (p is Property { Computed: false })
            {
                keys++;
            }
        }

        Emit(Op.NewObject, Math.Min(keys, 64));
        foreach (Node p in ol.Properties.Iter())
        {
            if (p is SpreadElement sp)
            {
                Expr(sp.Argument);
                Emit(Op.CopyDataProps);
                continue;
            }

            var prop = (Property)p;
            string? name = StaticKeyName(prop.Key, prop.Computed);
            switch (prop.PropertyKind)
            {
                case PropertyKind.Init:
                    if (name is not null)
                    {
                        if (name == "__proto__" && !prop.Shorthand && !prop.Computed)
                        {
                            Expr(prop.Value);
                            Emit(Op.SetProtoLiteral);
                        }
                        else
                        {
                            ExprNamed(prop.Value, name);
                            _f.ValS = prop.Start;
                            _f.ValE = prop.End;
                            Emit(Op.DefineField, NameConst(name), NewCache());
                            _f.ValS = -1;
                        }
                    }
                    else
                    {
                        Expr(prop.Key);
                        Emit(Op.ToPropKey);
                        bool anon = IsAnonymousFunctionDefinition(prop.Value);
                        // A class is named as it is defined, before its static elements run (15.7.14); a function afterwards.
                        _classNamedByKey = anon && prop.Value is ClassNode;
                        Expr(prop.Value);
                        if (anon && prop.Value is not ClassNode)
                        {
                            Emit(Op.SetFnNameKey, 0);
                        }

                        Emit(Op.DefineFieldComputed);
                    }

                    break;
                default:
                    MethodProperty(prop, name, 1);
                    break;
            }
        }
    }

    /// <summary>Defines a method, getter or setter on the object under the top of the stack (object literal or class prototype/constructor).</summary>
    private void MethodProperty(Property prop, string? name, int enumerableFlag)
    {
        var fn = (FunctionNode)prop.Value;
        int kindFlag = prop.PropertyKind == PropertyKind.Get ? 2 : prop.PropertyKind == PropertyKind.Set ? 4 : 0;
        MethodCommon(prop.Key, prop.Computed, name, fn, kindFlag | enumerableFlag);
    }

    private void MethodCommon(Node key, bool computed, string? name, FunctionNode fn, int flags)
    {
        string prefix = (flags & 2) != 0 ? "get " : (flags & 4) != 0 ? "set " : "";
        if (name is not null)
        {
            _nameHint = prefix + name;
            CompileClosure(fn);
            Emit(Op.DefineMethodOp, NameConst(name), flags);
        }
        else
        {
            Expr(key);
            Emit(Op.ToPropKey);
            _nameHint = "";
            CompileClosure(fn);
            Emit(Op.SetFnNameKey, (flags & 2) != 0 ? 1 : (flags & 4) != 0 ? 2 : 0);
            Emit(Op.DefineMethodOp, -1, flags);
        }
    }

    private void YieldExpr(YieldExpression y)
    {
        bool asyncGen = _f.IsAsync;
        if (y.IsDelegate)
        {
            IterableOperand(y.Argument!, isAwait: false, delegated: true);
            Expr(y.Argument!);
            // V8 names the operand of `yield*` only as an "intermediate value" unless it is a plain name.
            SetIterPosition(y.Argument!);
            Emit(Op.GetIterator, asyncGen ? 1 : 0, NameConst(y.Argument is Identifier or StringLiteral or NumberLiteral ? "\u0002" : WholeMessage + "yield* (intermediate value) is not iterable"));
            Emit(Op.PushUndef);
            JumpLabel ret = NewLabel();
            JumpLabel end = NewLabel();
            _f.CurP = y.Argument!.Start;
            Jump(Op.YieldStar, ret, asyncGen ? 1 : 0);
            Jump(Op.Jmp, end);
            Mark(ret);
            EmitReturnFromTop();
            Mark(end);
            return;
        }

        if (y.Argument is null)
        {
            Emit(Op.PushUndef);
        }
        else
        {
            Expr(y.Argument);
        }

        if (asyncGen)
        {
            Emit(Op.Await);
        }

        JumpLabel retL = NewLabel();
        JumpLabel cont = NewLabel();
        Jump(Op.Yield, retL, asyncGen ? 1 : 0);
        Jump(Op.Jmp, cont);
        Mark(retL);
        EmitReturnFromTop();
        Mark(cont);
    }

    /// <summary>The generator was resumed with return(value): run finally blocks and return the value on top of the stack.</summary>
    private void EmitReturnFromTop()
    {
        int saved = _f.Depth;
        if (_f.IsAsync)
        {
            Emit(Op.Await);
        }

        EmitReturn();
        _f.Depth = saved;
    }
}

/// <summary>A tagged-template call site: the strings that build the cached template object (13.2.8.4).</summary>
internal sealed class TemplateSite
{
    internal TemplateSite(List<string?> cooked, List<string> raw)
    {
        Cooked = cooked;
        Raw = raw;
    }

    internal List<string?> Cooked { get; }

    internal List<string> Raw { get; }
}
