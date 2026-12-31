using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

internal sealed partial class Compiler
{
    private void Assign(AssignmentExpression a, bool discard)
    {
        Node left = a.Left;
        bool logical = a.Operator is AssignOp.AndAssign or AssignOp.OrAssign or AssignOp.CoalesceAssign;
        BinaryOp? compound = CompoundOp(a.Operator);
        switch (left)
        {
            case Identifier dynId when Resolve(dynId.Name).Kind == RefKind.Dynamic:
                AssignDynamic(a, dynId, discard, logical, compound);
                return;
            case Identifier id:
                // 6.2.5.6 PutValue step 3: an unresolvable strict reference is decided when the reference is made,
                // before the right-hand side can create the global.
                int unboundGuard = -1;
                if (a.Operator == AssignOp.Assign && _f.Strict && Resolve(id.Name).Kind == RefKind.Global && a.Right is not (NumberLiteral or StringLiteral or BooleanLiteral or NullLiteral or FunctionNode))
                {
                    unboundGuard = NewTemp();
                    Emit(Op.GlobalUnbound, NameConst(id.Name));
                    Emit(Op.StoreLocal, unboundGuard);
                }

                if (a.Operator == AssignOp.Assign)
                {
                    ExprNamedUnlessParenthesized(a.Right, id);
                    if (unboundGuard >= 0)
                    {
                        JumpLabel bound = NewLabel();
                        Emit(Op.LoadLocal, unboundGuard);
                        Jump(Op.JmpIfFalse, bound);
                        Emit(Op.ThrowError, 1, NameConst(id.Name + " is not defined"));
                        Mark(bound);
                        FreeTemp(unboundGuard);
                    }
                }
                else if (logical)
                {
                    LoadIdent(id.Name);
                    JumpLabel end = NewLabel();
                    Jump(LogicalJump(a.Operator), end);
                    ExprNamedUnlessParenthesized(a.Right, id);
                    if (!discard)
                    {
                        Emit(Op.Dup);
                    }

                    StoreIdent(id.Name);
                    if (discard)
                    {
                        // The short-circuit path reaches `end` holding the value, so the storing path must hold one too: both then drop it.
                        Emit(Op.PushUndef);
                    }

                    Mark(end);
                    if (discard)
                    {
                        Emit(Op.Pop);
                    }

                    return;
                }
                else
                {
                    LoadIdent(id.Name);
                    Expr(a.Right);
                    SetSpan(a);
                    _f.CurP = OperatorPos(a.Left.End);
                    Emit(BinOp(compound!.Value));
                }

                if (!discard)
                {
                    Emit(Op.Dup);
                }

                _f.CurP = OperatorPos(a.Left.End);
                if (a.Operator == AssignOp.Assign)
                {
                    _f.ValS = a.Right.Start;
                    _f.ValE = a.Right.End;
                }

                StoreIdent(id.Name);
                _f.ValS = -1;
                return;

            case MemberExpression { Object: SuperExpression } sm:
                SuperAssign(a, sm, discard, logical, compound);
                return;

            case MemberExpression m:
                MemberAssign(a, m, discard, logical, compound);
                return;

            case CallExpression:
                Expr(left);
                Emit(Op.ThrowError, 1, NameConst("Invalid left-hand side in assignment"));
                if (discard)
                {
                    Emit(Op.Pop);
                }

                return;

            default:
                if (left is ArrayPattern)
                {
                    IterableOperand(a.Right, isAwait: false);
                }

                PatternSource(left, a.Right, unused: discard);
                if (!discard)
                {
                    Emit(Op.Dup);
                }

                DestructureText = SourceSlice(a.Right);
                _iterText = "\u0002";
                _destructureSpan = (a.Right.Start, a.Right.End);
                _destructurePos = OperatorPos(a.Left.End);
                BindTarget(left, BindMode.Assign);
                return;
        }
    }

    /// <summary>Assignment to a name that is looked up at run time (with, direct eval): resolve once, then read and write through that reference.</summary>
    private void AssignDynamic(AssignmentExpression a, Identifier id, bool discard, bool logical, BinaryOp? compound)
    {
        int nm = NameConst(id.Name);
        int strictBit = _f.Strict ? 1 : 0;
        Emit(Op.ResolveDynRef, nm);
        if (a.Operator == AssignOp.Assign)
        {
            ExprNamedUnlessParenthesized(a.Right, id);
        }
        else if (logical)
        {
            Emit(Op.Dup);
            Emit(Op.GetDynRef, nm);
            JumpLabel shortCircuit = NewLabel();
            JumpLabel done = NewLabel();
            Jump(LogicalJump(a.Operator), shortCircuit);
            ExprNamedUnlessParenthesized(a.Right, id);
            Emit(Op.PutDynRef, nm, strictBit | 2);
            Jump(Op.Jmp, done);
            _f.Depth++;
            Mark(shortCircuit);
            Emit(Op.Swap);
            Emit(Op.Pop);
            Mark(done);
            if (discard)
            {
                Emit(Op.Pop);
            }

            return;
        }
        else
        {
            Emit(Op.Dup);
            Emit(Op.GetDynRef, nm);
            Expr(a.Right);
            SetSpan(a);
            _f.CurP = OperatorPos(a.Left.End);
            Emit(BinOp(compound!.Value));
        }

        Emit(Op.PutDynRef, nm, strictBit | (discard ? 0 : 2));
    }

    private static Op LogicalJump(AssignOp op) => op switch
    {
        AssignOp.AndAssign => Op.JmpIfFalseKeep,
        AssignOp.OrAssign => Op.JmpIfTrueKeep,
        _ => Op.JmpIfNotNullishKeep,
    };

    private void SuperAssign(AssignmentExpression a, MemberExpression sm, bool discard, bool logical, BinaryOp? compound)
    {
        bool computed = sm.Computed;
        string? name = computed ? null : ((Identifier)sm.Property).Name;
        if (computed)
        {
            // The key is converted by the first GetValue, or by PutValue after the right-hand side (13.15.2).
            SuperKeyExpr(sm);
        }

        if (a.Operator == AssignOp.Assign)
        {
            Expr(a.Right);
        }
        else
        {
            if (computed)
            {
                Emit(Op.Dup);
                Emit(Op.GetSuperElem);
            }
            else
            {
                Emit(Op.GetSuper, NameConst(name!));
            }

            if (logical)
            {
                JumpLabel end = NewLabel();
                Jump(LogicalJump(a.Operator), end);
                Expr(a.Right);
                SuperStore(computed, name);
                if (computed)
                {
                    // The short-circuit path still holds [reference, value]: drop the reference.
                    JumpLabel done = NewLabel();
                    Jump(Op.Jmp, done);
                    _f.Depth++;
                    Mark(end);
                    Emit(Op.Swap);
                    Emit(Op.Pop);
                    Mark(done);
                }
                else
                {
                    Mark(end);
                }

                if (discard)
                {
                    Emit(Op.Pop);
                }

                return;
            }

            Expr(a.Right);
            Emit(BinOp(compound!.Value));
        }

        SuperStore(computed, name);
        if (discard)
        {
            Emit(Op.Pop);
        }
    }

    private void SuperStore(bool computed, string? name)
    {
        if (computed)
        {
            Emit(Op.SetSuperElem);
        }
        else
        {
            Emit(Op.SetSuper, NameConst(name!));
        }
    }

    /// <summary>The name V8 infers for a function assigned to <c>a.b.prototype.c</c>: the text with <c>.prototype</c> dropped.</summary>
    private string InferredTargetName(MemberExpression m)
    {
        string text = _source.Text.Substring(m.Start, Math.Min(m.End - m.Start, 120));
        text = text.Replace(".prototype", string.Empty, StringComparison.Ordinal);
        return text.StartsWith("this.", StringComparison.Ordinal) ? text[5..] : text;
    }

    private void MemberAssign(AssignmentExpression a, MemberExpression m, bool discard, bool logical, BinaryOp? compound)
    {
        bool isPrivate = m.Property is PrivateIdentifier;
        string? name = !m.Computed && !isPrivate ? ((Identifier)m.Property).Name : null;
        Expr(m.Object);
        if (isPrivate)
        {
            LoadPrivateName(((PrivateIdentifier)m.Property).Name);
        }
        else if (m.Computed)
        {
            Expr(m.Property);
            if (a.Operator != AssignOp.Assign)
            {
                Emit(Op.ToPropKey, 0, 1);
            }
        }

        int keyItems = isPrivate || m.Computed ? 1 : 0;
        SetSpan(m.Object);
        _f.CurP = OperatorPos(a.Left.End);
        if (a.Operator == AssignOp.Assign)
        {
            if (name is not null)
            {
                int funcsBefore = _f.Funcs.Count;
                ExprNamed(a.Right, string.Empty);
                if (_f.Funcs.Count == funcsBefore + 1 && a.Right is FunctionNode { Id: null } && m.Object is Identifier or MemberExpression or ThisExpression)
                {
                    _f.Funcs[^1].InferredName = InferredTargetName(m);
                }
            }
            else
            {
                Expr(a.Right);
            }

            SetSpan(m.Object);
            _f.CurP = OperatorPos(a.Left.End);
            // A traced replay points at this write when the stored value later turns out to be the problem.
            _f.ValS = a.Start;
            _f.ValE = a.End;
            StoreMember(m, name, isPrivate);
            _f.ValS = -1;
        }
        else
        {
            Emit(keyItems == 1 ? Op.Dup2 : Op.Dup);
            LoadMember(m, name, isPrivate);
            if (logical)
            {
                JumpLabel shortL = NewLabel();
                JumpLabel end = NewLabel();
                Jump(LogicalJump(a.Operator), shortL);
                Expr(a.Right);
                SetSpan(m.Object);
                _f.CurP = OperatorPos(a.Left.End);
                StoreMember(m, name, isPrivate);
                Jump(Op.Jmp, end);
                // Short-circuit: the stack holds [obj, (key), val]; keep only val.
                _f.Depth += keyItems == 1 ? 2 : 1;
                Mark(shortL);
                if (keyItems == 1)
                {
                    Emit(Op.Swap);
                    Emit(Op.Pop);
                    Emit(Op.Swap);
                    Emit(Op.Pop);
                }
                else
                {
                    Emit(Op.Swap);
                    Emit(Op.Pop);
                }

                Mark(end);
            }
            else
            {
                Expr(a.Right);
                SetSpan(a);
                _f.CurP = OperatorPos(a.Left.End);
                Emit(BinOp(compound!.Value));
                SetSpan(m.Object);
                _f.CurP = OperatorPos(a.Left.End);
                StoreMember(m, name, isPrivate);
            }
        }

        if (discard)
        {
            Emit(Op.Pop);
        }
    }

    private void LoadMember(MemberExpression m, string? name, bool isPrivate)
    {
        if (isPrivate)
        {
            Emit(Op.PrivateGet);
        }
        else if (m.Computed)
        {
            Emit(Op.GetElem);
        }
        else
        {
            Emit(Op.GetProp, NameConst(name!), NewCache());
        }
    }

    private void StoreMember(MemberExpression m, string? name, bool isPrivate)
    {
        if (isPrivate)
        {
            Emit(Op.PrivateSet);
        }
        else if (m.Computed)
        {
            Emit(Op.SetElem);
        }
        else
        {
            Emit(Op.SetProp, NameConst(name!), NewCache());
        }
    }

    private void Update(UpdateExpression u, bool discard)
    {
        Op op = u.IsIncrement ? Op.Inc : Op.Dec;
        bool keepOld = !u.IsPrefix && !discard;
        switch (u.Argument)
        {
            case Identifier dynId when Resolve(dynId.Name).Kind == RefKind.Dynamic:
                {
                    // The reference is resolved before the read and used for the write (6.2.5.6 PutValue), even if the binding is gone by then.
                    int nm = NameConst(dynId.Name);
                    int strictBit = _f.Strict ? 1 : 0;
                    Emit(Op.ResolveDynRef, nm);
                    Emit(Op.Dup);
                    Emit(Op.GetDynRef, nm);
                    Emit(Op.ToNumeric);
                    int t = NewTemp();
                    if (keepOld)
                    {
                        Emit(Op.Dup);
                        Emit(Op.StoreLocal, t);
                    }

                    Emit(op);
                    Emit(Op.PutDynRef, nm, strictBit | (u.IsPrefix && !discard ? 2 : 0));
                    if (keepOld)
                    {
                        Emit(Op.LoadLocal, t);
                    }

                    FreeTemp(t);
                    return;
                }

            case Identifier id:
                LoadIdent(id.Name);
                Emit(Op.ToNumeric);
                if (keepOld)
                {
                    Emit(Op.Dup);
                }

                Emit(op);
                if (u.IsPrefix && !discard)
                {
                    Emit(Op.Dup);
                }

                StoreIdent(id.Name);
                return;
            case MemberExpression { Object: SuperExpression } sm:
                {
                    bool computed = sm.Computed;
                    string? name = computed ? null : ((Identifier)sm.Property).Name;
                    if (computed)
                    {
                        SuperKeyExpr(sm);
                        Emit(Op.Dup);
                        Emit(Op.GetSuperElem);
                    }
                    else
                    {
                        Emit(Op.GetSuper, NameConst(name!));
                    }

                    Emit(Op.ToNumeric);
                    int t = NewTemp();
                    if (keepOld)
                    {
                        Emit(Op.Dup);
                        Emit(Op.StoreLocal, t);
                    }

                    Emit(op);
                    SuperStore(computed, name);
                    if (keepOld)
                    {
                        Emit(Op.Pop);
                        Emit(Op.LoadLocal, t);
                    }
                    else if (discard)
                    {
                        Emit(Op.Pop);
                    }

                    FreeTemp(t);
                    return;
                }

            case MemberExpression m:
                {
                    bool isPrivate = m.Property is PrivateIdentifier;
                    string? name = !m.Computed && !isPrivate ? ((Identifier)m.Property).Name : null;
                    Expr(m.Object);
                    if (isPrivate)
                    {
                        LoadPrivateName(((PrivateIdentifier)m.Property).Name);
                    }
                    else if (m.Computed)
                    {
                        Expr(m.Property);
                        Emit(Op.ToPropKey, 0, 1);
                    }

                    SetSpan(m.Object);
                    Emit(isPrivate || m.Computed ? Op.Dup2 : Op.Dup);
                    LoadMember(m, name, isPrivate);
                    Emit(Op.ToNumeric);
                    int t = NewTemp();
                    if (keepOld)
                    {
                        Emit(Op.Dup);
                        Emit(Op.StoreLocal, t);
                    }

                    Emit(op);
                    StoreMember(m, name, isPrivate);
                    if (keepOld)
                    {
                        Emit(Op.Pop);
                        Emit(Op.LoadLocal, t);
                    }
                    else if (discard)
                    {
                        Emit(Op.Pop);
                    }

                    FreeTemp(t);
                    return;
                }

            default:
                Expr(u.Argument);
                Emit(Op.ThrowError, 1, NameConst("Invalid left-hand side expression in " + (u.IsPrefix ? "prefix" : "postfix") + " operation"));
                if (discard)
                {
                    Emit(Op.Pop);
                }

                return;
        }
    }

    // ---- destructuring and binding --------------------------------------------------------------

    /// <summary>Binds or assigns the value on top of the stack to <paramref name="t"/> (consuming it).</summary>
    private void BindTarget(Node t, BindMode mode, PreRef? pre = null)
    {
        EnsureStack(); // patterns nest as deeply as expressions do
        switch (t)
        {
            case Identifier id:
                if (pre?.DynName is not null)
                {
                    int dv = NewTemp();
                    Emit(Op.StoreLocal, dv);
                    Emit(Op.LoadLocal, pre.Obj);
                    FreeTemp(pre.Obj);
                    Emit(Op.LoadLocal, dv);
                    FreeTemp(dv);
                    Emit(Op.PutDynRef, NameConst(id.Name), _f.Strict ? 1 : 0);
                }
                else if (mode == BindMode.Init)
                {
                    InitIdent(id.Name);
                }
                else
                {
                    StoreIdent(id.Name);
                }

                break;
            case MemberExpression { Object: SuperExpression } sm:
                if (sm.Computed)
                {
                    int tv = NewTemp();
                    Emit(Op.StoreLocal, tv);
                    if (pre is not null)
                    {
                        Emit(Op.LoadLocal, pre.Key);
                        FreeTemp(pre.Key);
                    }
                    else
                    {
                        SuperKeyExpr(sm);
                    }

                    Emit(Op.LoadLocal, tv);
                    Emit(Op.SetSuperElem);
                    FreeTemp(tv);
                }
                else
                {
                    Emit(Op.SetSuper, NameConst(((Identifier)sm.Property).Name));
                }

                Emit(Op.Pop);
                break;
            case MemberExpression m:
                {
                    int tv = NewTemp();
                    Emit(Op.StoreLocal, tv);
                    if (pre is not null)
                    {
                        Emit(Op.LoadLocal, pre.Obj);
                        FreeTemp(pre.Obj);
                    }
                    else
                    {
                        Expr(m.Object);
                    }

                    if (m.Property is PrivateIdentifier pi)
                    {
                        if (pre is not null)
                        {
                            Emit(Op.LoadLocal, pre.Key);
                            FreeTemp(pre.Key);
                        }
                        else
                        {
                            LoadPrivateName(pi.Name);
                        }

                        Emit(Op.LoadLocal, tv);
                        Emit(Op.PrivateSet);
                    }
                    else if (m.Computed)
                    {
                        if (pre is not null)
                        {
                            Emit(Op.LoadLocal, pre.Key);
                            FreeTemp(pre.Key);
                        }
                        else
                        {
                            Expr(m.Property);
                        }

                        Emit(Op.LoadLocal, tv);
                        Emit(Op.SetElem);
                    }
                    else
                    {
                        Emit(Op.LoadLocal, tv);
                        Emit(Op.SetProp, NameConst(((Identifier)m.Property).Name), NewCache());
                    }

                    Emit(Op.Pop);
                    FreeTemp(tv);
                    break;
                }

            case AssignmentPattern ap:
                {
                    JumpLabel have = NewLabel();
                    Jump(Op.JmpIfNotUndefKeep, have);
                    if (ap.Left is Identifier lid)
                    {
                        ExprNamed(ap.Right, lid.Name);
                    }
                    else
                    {
                        Expr(ap.Right);
                    }

                    Mark(have);
                    BindTarget(ap.Left, mode, pre);
                    break;
                }

            case ArrayPattern arr:
                ArrayPatternBind(arr, mode);
                break;
            case ObjectPattern obj:
                ObjectPatternBind(obj, mode);
                break;
            case CallExpression:
                // Annex B "Runtime Errors for Function Call Assignment Targets": the call runs, then the
                // reference it would produce is rejected with a ReferenceError (the result is never converted).
                Emit(Op.Pop);
                Expr(t);
                Emit(Op.Pop);
                Emit(Op.ThrowError, 1, NameConst("Invalid left-hand side in assignment"));
                break;
            default:
                throw new NotSupportedException("binding target " + t.Kind);
        }
    }

    /// <summary>The parts of an assignment target's reference, evaluated ahead of the value they will receive.</summary>
    private sealed class PreRef
    {
        internal int Obj = -1;
        internal int Key = -1;

        /// <summary>Set when the target is a name looked up at run time (with, direct eval): <see cref="Obj"/> then holds the resolved reference.</summary>
        internal string? DynName;
    }

    /// <summary>
    /// ECMA-262 13.15.5.5-13.15.5.6 (DestructuringAssignmentEvaluation): for a property-reference target the reference is evaluated
    /// before the value is read from the iterator or object, so its side effects and errors come first.
    /// </summary>
    private PreRef? PreEvalTarget(Node? t, BindMode mode)
    {
        if (mode == BindMode.Init)
        {
            return null;
        }

        Node? target = t is AssignmentPattern ap ? ap.Left : t;
        if (target is Identifier dynId && Resolve(dynId.Name).Kind == RefKind.Dynamic)
        {
            // ECMA-262 8.6.3 KeyedBindingInitialization / 13.15.5.5: ResolveBinding runs before the value is read, so a with
            // object's `has` trap (and any error) comes first.
            var dyn = new PreRef { Obj = NewTemp(), DynName = dynId.Name };
            Emit(Op.ResolveDynRef, NameConst(dynId.Name));
            Emit(Op.StoreLocal, dyn.Obj);
            return dyn;
        }

        if (target is not MemberExpression m)
        {
            return null;
        }

        var p = new PreRef();
        if (m.Object is SuperExpression)
        {
            if (m.Computed)
            {
                p.Key = NewTemp();
                SuperKeyExpr(m);
                Emit(Op.StoreLocal, p.Key);
            }

            return p;
        }

        p.Obj = NewTemp();
        Expr(m.Object);
        Emit(Op.StoreLocal, p.Obj);
        if (m.Property is PrivateIdentifier pi)
        {
            p.Key = NewTemp();
            LoadPrivateName(pi.Name);
            Emit(Op.StoreLocal, p.Key);
        }
        else if (m.Computed)
        {
            p.Key = NewTemp();
            Expr(m.Property);
            Emit(Op.StoreLocal, p.Key);
        }

        return p;
    }

    // Set while the next array pattern takes a source that PatternSource made private to it.
    private bool _literalSource;

    /// <summary>
    /// Compiles the value a pattern is applied to. An array literal written there is seen by nothing but the pattern, so an array pattern
    /// can take one that the realm uses again, and need no iterator object, while iteration is untouched (checked at run time).
    /// </summary>
    private void PatternSource(Node pattern, Node source, bool unused)
    {
        int at = _f.Ops.Count;
        bool pooled = _fast && unused && pattern is ArrayPattern && source is ArrayLiteral { Elements.Count: > 0 and <= LiteralSources.MaxLength } literal
            && IsDense(literal);
        _pooledLiteral = pooled;
        Expr(source);
        if (pooled && _f.Ops[at].Op == Op.NewArray)
        {
            _f.Ops[at] = new Instr { Op = Op.NewArrayLit, A = ((ArrayLiteral)source).Elements.Count };
            _literalSource = true;
        }
    }

    private static bool IsDense(ArrayLiteral literal)
    {
        foreach (Node? element in literal.Elements)
        {
            if (element is null or SpreadElement)
            {
                return false;
            }
        }

        return true;
    }

    private void ArrayPatternBind(ArrayPattern arr, BindMode mode)
    {
        bool literalSource = _literalSource;
        _literalSource = false;
        int ds = _f.CurS;
        int de = _f.CurE;
        if (_destructureSpan is var (spS, spE))
        {
            SetSpan(spS, spE);
            if (_destructurePos >= 0)
            {
                _f.CurP = _destructurePos;
            }
        }

        // V8 names the source expression only for a plain declaration initializer; every other pattern names the value's type.
        Emit(literalSource ? Op.GetIteratorLit : Op.GetIterator, 0, NameConst(_paramPattern ? "\u0002" : _iterText));
        _iterText = "\u0002";
        SetSpan(ds, de);
        int done = NewTemp();
        Emit(Op.PushFalse);
        Emit(Op.StoreLocal, done);
        JumpLabel handler = NewLabel();
        JumpLabel end = NewLabel();
        Jump(Op.TryEnter, handler);
        int depth = _f.Depth;
        // A generator resumed with a return completion inside the pattern leaves through this entry and closes the iterator
        // (13.15.5.5 step 6 / IteratorClose with a return completion).
        var tc = new Control { Kind = Control.K.Try, DoneTemp = done, StackItems = depth };
        _f.Controls.Add(tc);
        foreach (Node? el in arr.Elements.Iter())
        {
            if (el is null)
            {
                Emit(Op.IterStep, done);
                Emit(Op.Pop);
            }
            else if (el is RestElement re)
            {
                PreRef? pre = PreEvalTarget(re.Argument, mode);
                Emit(Op.IterRest, done);
                BindTarget(re.Argument, mode, pre);
            }
            else
            {
                PreRef? pre = PreEvalTarget(el, mode);
                Emit(Op.IterStep, done);
                BindTarget(el, mode, pre);
            }
        }

        PopControl(tc);
        Emit(Op.TryLeave);
        Emit(literalSource ? Op.IterCloseLit : Op.IterCloseIfNotDone, done);
        Emit(Op.Pop);
        Emit(Op.Pop);
        Jump(Op.Jmp, end);
        _f.Depth = depth + 1;
        Mark(handler);
        Emit(Op.SaveThrow);
        Emit(Op.IterCloseSilent, done);
        Emit(Op.Rethrow);
        _f.Depth = depth - 2;
        Mark(end);
        FreeTemp(done);
    }

    // True while binding a parameter pattern, whose failure message names the value because no source expression produced it.
    private bool _paramPattern;

    // True while binding a pattern that is the value of a property of an enclosing pattern: V8 words its failure as a plain read.
    private bool _nestedPattern;

    /// <summary>The text for "x is not iterable" in the next array pattern; "\u0002" asks for the value-type wording.</summary>
    private string _iterText = "\u0002";

    private void ObjectPatternBind(ObjectPattern obj, BindMode mode)
    {
        _iterText = "\u0002";
        string? first = null;
        bool hasRest = false;
        foreach (Node p in obj.Properties.Iter())
        {
            if (p is RestElement)
            {
                hasRest = true;
            }
            else if (first is null && p is Property pr)
            {
                first = StaticKeyName(pr.Key, pr.Computed);
            }
        }

        int cs = _f.CurS;
        int ce = _f.CurE;
        if (_destructureSpan is var (spS, spE))
        {
            SetSpan(spS, spE);
        }

        _f.CurP = obj.Properties.Count > 0 && obj.Properties[0] is Property { } firstProp ? firstProp.Key.Start : obj.Start;
        string sourceText = _nestedPattern ? "\u0001" : DestructureText;
        Emit(Op.CheckObjectCoercibleDestructure, first is null ? -1 : NameConst(first), NameConst(sourceText));
        SetSpan(cs, ce);
        int keys = -1;
        if (hasRest)
        {
            keys = NewTemp();
            Emit(Op.NewArray);
            Emit(Op.StoreLocal, keys);
        }

        foreach (Node p in obj.Properties.Iter())
        {
            if (p is RestElement re)
            {
                PreRef? restPre = PreEvalTarget(re.Argument, mode);
                Emit(Op.LoadLocal, keys);
                Emit(Op.ObjectRest);
                BindTarget(re.Argument, mode, restPre);
                FreeTemp(keys);
                return;
            }

            var prop = (Property)p;
            string? name = StaticKeyName(prop.Key, prop.Computed);
            PreRef? keyPre = null;
            Emit(Op.Dup);
            if (name is not null)
            {
                if (hasRest)
                {
                    Emit(Op.LoadLocal, keys);
                    PushString(name);
                    Emit(Op.ArrayPush);
                    Emit(Op.Pop);
                }

                keyPre = PreEvalTarget(prop.Value, mode);
                Emit(Op.GetProp, NameConst(name), NewCache());
            }
            else
            {
                Expr(prop.Key);
                Emit(Op.ToPropKey);
                if (hasRest)
                {
                    Emit(Op.Dup);
                    Emit(Op.LoadLocal, keys);
                    Emit(Op.Swap);
                    Emit(Op.ArrayPush);
                    Emit(Op.Pop);
                }

                keyPre = PreEvalTarget(prop.Value, mode);
                Emit(Op.GetElem);
            }

            bool wasNested = _nestedPattern;
            _nestedPattern = prop.Value is ObjectPattern or AssignmentPattern { Left: ObjectPattern };
            BindTarget(prop.Value, mode, keyPre);
            _nestedPattern = wasNested;
        }

        Emit(Op.Pop);
    }
}
