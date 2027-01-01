using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

internal sealed partial class Compiler
{
    // ---- functions ----------------------------------------------------------------------------

    // Set for the script that CreateDynamicFunction assembles: its outermost function expression is the first one compiled.
    private bool _unboundFunctionName;

    private void FunctionExpr(FunctionNode fn)
    {
        bool unbound = _unboundFunctionName;
        _unboundFunctionName = false;
        if (fn.Id is not null && !fn.IsArrow && fn.Flavor == FunctionFlavor.Normal)
        {
            // Nothing can see a binding that is never named, so the scope that would hold it is left out: one environment less for
            // each evaluation. A report still offers the name from inside the function.
            if (fn.SelfNameUnused && !unbound)
            {
                CompileClosure(fn);
                _f.Funcs[^1].UnboundSelfName = fn.Id.Name;
                return;
            }

            // A named function expression sees its own name in an extra scope (15.2.5 InstantiateOrdinaryFunctionExpression).
            // CreateDynamicFunction (20.2.1.1.1) names its function without binding the name, so its scope holds an unnameable slot.
            string binding = unbound ? "" : fn.Id.Name;
            var info = new ScopeInfo { Names = [binding], Kinds = [ScopeInfo.KFuncName], Template = new JsValue[1], ChargeAtCreate = ChargeScopesAtCreate };
            _f.Scopes.Add(info);
            var cs = new CScope { Parent = _scope, Info = info, Slots = new Dictionary<string, int> { [binding] = 0 } };
            _scope = cs;
            Emit(Op.PushScope, _f.Scopes.Count - 1);
            CompileClosure(fn);
            Emit(Op.Dup);
            Emit(Op.InitSlot, 0, 0);
            _scope = cs.Parent;
            Emit(Op.PopScope);
            return;
        }

        CompileClosure(fn);
    }

    private void CompileClosure(FunctionNode fn)
    {
        string name = _nameHint ?? fn.Id?.Name ?? "";
        _nameHint = null;
        FunctionCode code;
        if (fn.Detached)
        {
            // Compiled as if written outside the function around it, whose environment MakeClosure then passes by.
            CScope? inside = _scope;
            _scope = _f.OuterScope;
            code = CompileFunctionBody(fn, name);
            _scope = inside;
            code.Detached = true;

            // Its object can be told from no other: called at once, strict (no arguments.callee, never anyone's `caller`), and
            // without a name of its own to say.
            code.Unobservable = fn.IsStrict;
        }
        else
        {
            code = CompileFunctionBody(fn, name);
        }

        _f.Funcs.Add(code);
        Emit(Op.MakeClosure, _f.Funcs.Count - 1);
    }

    private static int ExpectedArgs(IReadOnlyList<Node> ps)
    {
        int n = 0;
        foreach (Node p in ps.Iter())
        {
            if (p is AssignmentPattern or RestElement)
            {
                break;
            }

            n++;
        }

        return n;
    }

    /// <summary>Set by <see cref="RunCell"/> for the one function it compiles next: the body of an async script cell, whose top-level declarations live in the global environment.</summary>
    private bool _cellBody;

    private FunctionCode CompileFunctionBody(FunctionNode fn, string name, int srcStart = -1, int srcEnd = -1)
    {
        bool cell = _cellBody;
        _cellBody = false;
        var code = new FunctionCode
        {
            Name = name,
            Length = ExpectedArgs(fn.Params),
            Strict = fn.IsStrict,
            IsAsync = fn.IsAsync,
            IsGenerator = fn.IsGenerator,
            Kind = fn.IsArrow ? FunctionKind.Arrow : fn.Flavor switch
            {
                FunctionFlavor.Getter => FunctionKind.Getter,
                FunctionFlavor.Setter => FunctionKind.Setter,
                FunctionFlavor.Method => FunctionKind.Method,
                FunctionFlavor.BaseConstructor => FunctionKind.ClassConstructor,
                FunctionFlavor.DerivedConstructor => FunctionKind.DerivedConstructor,
                _ => FunctionKind.Normal,
            },
            Source = _source,
            SrcStart = srcStart >= 0 ? srcStart : fn.Start,
            SrcEnd = srcEnd >= 0 ? srcEnd : fn.End,
            HasParamExpressions = fn.Scope.HasParameterExpressions,
            UsesOuterThis = fn.IsArrow && (fn.UsesThis || fn.HasDirectEval),
        };
        if (fn.HostData is not null)
        {
            code.Host = new HostInfo { Data = fn.HostData };
        }

        // The bytecode is made at the first call: most functions of a large script are never run. A cell body is called at once.
        // Until then the function keeps its own part of the tree and nothing else: the link up from its scope would keep the whole
        // tree, and nothing reads it once the parser is done. Trees a caller built are copied before they get here.
        fn.Scope.Parent = null;
        var pending = new PendingBody(fn, _scope, EffectiveKind(_f), _fast, _tailCalls, _evalUnit, _unknownParent);
        if (cell)
        {
            CompileBody(code, pending, cell: true);
        }
        else
        {
            code.Pending = pending;
            if (!_template && fn is { Lazy: not null, Body: BlockStatement { Body.Count: > 0 } } && Agent.CurrentOrNull is { } agent)
            {
                (agent.UncalledWithBodies ??= []).Add(code);
            }
        }

        return code;
    }

    /// <summary>
    /// Takes the bodies of the functions in <paramref name="codes"/> that have still not been called out of their trees; a later first
    /// call parses them again, as for a body the parser left out. Called between entries, when no code is being compiled or run.
    /// </summary>
    internal static void DropBodies(List<FunctionCode> codes)
    {
        foreach (FunctionCode code in codes)
        {
            if (code.Pending is { } p)
            {
                code.Pending = p with { Node = Syntax.Parser.WithoutBody(p.Node) };
            }
        }
    }

    /// <summary>Compiles the body of a function that has not run yet; the frame about to be made for it needs its bytecode.</summary>
    internal static void CompilePending(FunctionCode code) => WithStack(() => CompilePendingHere(code));

    private static bool CompilePendingHere(FunctionCode code)
    {
        if (code.Origin is not { } origin)
        {
            CompilePendingBody(code, template: false);
            return true;
        }

        FunctionCode? body = Volatile.Read(ref origin.Body);
        if (body is null)
        {
            // Compiled aside and published whole: engines on other threads read the template.
            var made = origin.ShallowCopy();
            CompilePendingBody(made, template: true);
            body = Interlocked.CompareExchange(ref origin.Body, made, null) ?? made;
        }

        code.TakeBody(body);
        return true;
    }

    private static void CompilePendingBody(FunctionCode code, bool template)
    {
        PendingBody p = code.Pending!;
        if (p.Node is { Lazy: { } lazy, Body: BlockStatement { Body.Count: 0 } })
        {
            FunctionNode? node = Volatile.Read(ref lazy.Reparsed);
            if (node is null)
            {
                node = Syntax.Parser.Reparse(code.Source, p.Node) ?? throw Errors.Range("Maximum call stack size exceeded");

                // A template spares the engines that follow the parse as well as the compile, so its tree is not kept.
                if (lazy.Keep && !template)
                {
                    if (lazy.Seen)
                    {
                        node = Interlocked.CompareExchange(ref lazy.Reparsed, node, null) ?? node;
                        lazy.Known.NoteReparsed();
                    }
                    else
                    {
                        lazy.Seen = true;
                    }
                }
            }

            p = p with { Node = node };
        }

        var c = new Compiler(code.Source, p.EvalUnit, p.Fast, p.TailCalls) { _unknownParent = p.UnknownParent, _template = template };
        c.CompileBody(code, p, cell: false);

        // Only now, so that a compile stopped by a very deep tree on a nearly full host stack is tried again at the next call.
        code.Pending = null;
    }

    private void CompileBody(FunctionCode code, PendingBody pending, bool cell)
    {
        FunctionNode fn = pending.Node;
        FnState outerF = _f;
        CScope? outerScope = _scope;
        _scope = pending.Scope;
        var f = new FnState(_fnPool)
        {
            OuterScope = pending.Scope,
            EnclosingKind = pending.EnclosingKind,
            Strict = code.Strict,
            IsAsync = code.IsAsync,
            IsGenerator = code.IsGenerator,
            Kind = code.Kind,
        };
        if (cell)
        {
            // Like a script, a cell's value is its completion value, kept in the first local.
            f.CompletionTemp = 0;
            f.NumLocals = 1;
        }

        _f = f;
        SetSpan(fn.Start, fn.End);
        if (cell)
        {
            Emit(Op.PushUndef);
            Emit(Op.StoreLocal, 0);
        }

        // The parameter list's scope flag is also set by a pattern or rest element alone. Only a default value or computed key can
        // run code that sees an uninitialized parameter or the body's bindings, so only those need the dead zone and a second scope.
        bool paramsTdz = fn.Scope.HasParameterExpressions && ContainsExpression(fn.Params);
        bool needsArguments = !fn.IsArrow && (fn.UsesArguments || fn.HasDirectEval);
        if (needsArguments)
        {
            Binding? existing = fn.Scope.Lookup("arguments");
            // 10.2.11 steps 17-18: a parameter named "arguments" always shadows the object; a lexical or function declaration
            // of that name does so only when there are no parameter expressions.
            if (existing is not null && existing.Kind != BindingKind.Var && existing.Kind != BindingKind.AnnexBFunctionVar && (existing.Kind == BindingKind.Parameter || !paramsTdz))
            {
                needsArguments = false;
            }
        }

        // ECMA-262 10.2.11 steps 27-28: with parameter expressions the body's vars live in their own environment, so closures
        // made in the parameter list never see them.
        bool splitBody = paramsTdz && fn.Body is BlockStatement;
        // A mapped arguments object holds the parameters' environment, so such a function keeps it.
        bool mappedArguments = needsArguments && !fn.IsStrict && fn.HasSimpleParameterList;
        // The parameter and body scopes are told apart at compile time only, so both can live in the frame when nothing can capture them.
        bool canElide = !cell && !mappedArguments && !(fn.Body is BlockStatement fb && HasUsing(fb.Body));
        CScope? top = EnterScope(fn.Scope, true, needsArguments ? ["arguments"] : null, fn.HasDirectEval, paramsTdz, cell ? static _ => false : splitBody ? static b => b.Kind == BindingKind.Parameter : null, canElide: canElide);
        _f.FunctionTopScope = top;
        if (splitBody && top?.Info is not null)
        {
            top.Info.IsParamScope = true;
        }

        // Function parameters (10.2.11 FunctionDeclarationInstantiation).
        if (needsArguments)
        {
            bool mapped = !fn.IsStrict && fn.HasSimpleParameterList;
            int table = -1;
            if (mapped)
            {
                var map = new int[fn.Params.Count];
                var seen = new HashSet<string>();
                for (int i = fn.Params.Count - 1; i >= 0; i--)
                {
                    string pn = ((Identifier)fn.Params[i]).Name;
                    map[i] = seen.Add(pn) ? top!.Slots![pn] : -1;
                }

                table = AddTable(map);
            }

            // A direct eval or with statement can reach the binding by name, and a generator or async function outlives the argument
            // values its caller holds.
            _f.LazyArguments = _fast && !_evalUnit && !fn.HasDirectEval && !fn.IsGenerator && !fn.IsAsync && !fn.Scope.ContainsWith && fn.HasSimpleParameterList
                && !ArrowReadsArguments(fn);
            if (_f.LazyArguments)
            {
                code.LazyArgumentsMap = mapped ? (int[])_f.Tables[table] : null;
                Emit(Op.LazyArguments, mapped ? 1 : 0);
            }
            else
            {
                Emit(Op.CreateArguments, table, mapped ? 1 : 0);
            }

            InitIdent("arguments");
        }

        for (int i = 0; i < fn.Params.Count; i++)
        {
            Node p = fn.Params[i];
            switch (p)
            {
                case Identifier id:
                    Emit(Op.LoadArg, i);
                    InitIdent(id.Name);
                    break;
                case RestElement re:
                    Emit(Op.CollectRest, i);
                    DestructureText = "undefined";
                    _destructureSpan = (re.Argument.Start, re.Argument.End);
                    _destructurePos = -1;
                    BindTarget(re.Argument, BindMode.Init);
                    break;
                default:
                    Emit(Op.LoadArg, i);
                    DestructureText = "undefined";
                    _destructureSpan = (p.Start, p.End);
                    _destructurePos = -1;
                    _paramPattern = true;
                    BindTarget(p, BindMode.Init);
                    _paramPattern = false;
                    break;
            }
        }

        if (fn.Body is BlockStatement body)
        {
            if (splitBody)
            {
                CScope? bodyTop = EnterScope(fn.Scope, true, null, fn.HasDirectEval, false, static b => b.Kind != BindingKind.Parameter || b.AlsoVar, canElide);
                foreach (Binding b in fn.Scope.Bindings.Iter())
                {
                    // A var that shares a parameter's name starts with the parameter's value.
                    if ((b.Kind == BindingKind.Parameter && b.AlsoVar) || (needsArguments && b.Name == "arguments" && b.Kind != BindingKind.Parameter))
                    {
                        if (bodyTop is { Elided: true })
                        {
                            // Both scopes are decided by the same facts, so the parameter is a frame slot too.
                            if (top!.Locals!.TryGetValue(b.Name, out FrameVar? from) && bodyTop.Locals!.TryGetValue(b.Name, out FrameVar? to))
                            {
                                Emit(Op.LoadLocal, from.Index);
                                Emit(Op.StoreLocal, to.Index);
                                to.Initialized = true;
                            }
                        }
                        else if (bodyTop is not null && top!.Slots!.TryGetValue(b.Name, out int fromSlot) && bodyTop.Slots!.TryGetValue(b.Name, out int toSlot))
                        {
                            Emit(Op.LoadSlot, 1, fromSlot);
                            Emit(Op.InitSlot, 0, toSlot);
                        }
                    }
                }
            }

            if (!cell)
            {
                HoistFunctions(body.Body);
            }

            if (fn.IsGenerator)
            {
                Emit(Op.GenStart);
            }

            Statements(body.Body, (body.End - 1, body.End));
            if (cell)
            {
                Emit(Op.LoadLocal, 0);
                Emit(Op.Return);
            }
            else
            {
                Emit(Op.ReturnUndef);
            }
        }
        else
        {
            if (fn.IsGenerator)
            {
                Emit(Op.GenStart);
            }

            ExprTail(fn.Body);
            Emit(Op.Return);
        }

        Finish(f, code);
        _f = outerF;
        _scope = outerScope;
    }

    /// <summary>ContainsExpression of a parameter list (ECMA-262 8.6.3): a default value or a computed property key anywhere in it.</summary>
    private static bool ContainsExpression(IReadOnlyList<Node> parameters)
    {
        // A list of work, not recursion: patterns nest as deep as the source does.
        var pending = new Stack<Node>();
        foreach (Node p in parameters)
        {
            pending.Push(p);
        }

        while (pending.TryPop(out Node? node))
        {
            switch (node)
            {
                case Identifier:
                    break;
                case RestElement rest:
                    pending.Push(rest.Argument);
                    break;
                case ArrayPattern array:
                    foreach (Node? element in array.Elements)
                    {
                        if (element is not null)
                        {
                            pending.Push(element);
                        }
                    }

                    break;
                case ObjectPattern pattern:
                    foreach (Node property in pattern.Properties)
                    {
                        pending.Push(property);
                    }

                    break;
                case Property property when !property.Computed:
                    pending.Push(property.Value);
                    break;
                default:
                    return true;
            }
        }

        return false;
    }

    // ---- classes -------------------------------------------------------------------------------

    // A property write takes its strictness from the function it is in. Those of class code inside a sloppy function say so themselves.
    private void ThrowOnFailedWrites(int from)
    {
        for (int at = from; at < _f.Ops.Count; at++)
        {
            Instr i = _f.Ops[at];
            Op strict = i.Op switch
            {
                Op.SetProp => Op.SetPropStrict,
                Op.SetElem => Op.SetElemStrict,
                Op.SetSuper => Op.SetSuperStrict,
                Op.SetSuperElem => Op.SetSuperElemStrict,
                _ => i.Op,
            };
            if (strict != i.Op)
            {
                i.Op = strict;
                _f.Ops[at] = i;
            }
        }
    }

    // Set while the initializer of a computed field is compiled and is itself an anonymous class: the key arrives as the argument of
    // the initializer, and names the class before any of its static elements run (15.7.14).
    private bool _classNamedByArgument;

    // The same for an anonymous class under a computed key of an object literal, where the key is on the stack below the class.
    private bool _classNamedByKey;

    private void ClassExpr(ClassNode cn)
    {
        bool namedByArgument = _classNamedByArgument;
        _classNamedByArgument = false;
        bool namedByKey = _classNamedByKey;
        _classNamedByKey = false;
        string className = _nameHint ?? cn.Id?.Name ?? "";
        _nameHint = null;
        var priv = new List<string>();
        foreach (string pn in cn.Scope.PrivateNames)
        {
            priv.Add("#" + pn.TrimStart('#'));
        }

        CScope? cs = EnterScope(cn.Scope, false, priv);
        var scopeCtl = new Control { Kind = Control.K.Scope };
        if (cs is not null)
        {
            _f.Controls.Add(scopeCtl);
        }

        foreach (string pn in priv)
        {
            Emit(Op.NewPrivateName, NameConst(pn));
            Ref r = Resolve(pn);
            Emit(Op.InitSlot, r.Hops, r.Slot);
        }

        // 15.7: all of a class is strict code, the heritage and the computed keys that run in this function included.
        bool outerStrict = _f.Strict;
        _f.Strict = true;
        int firstOp = _f.Ops.Count;

        bool hasHeritage = cn.SuperClass is not null;
        if (hasHeritage)
        {
            Expr(cn.SuperClass!);
        }

        MethodDefinition? ctorDef = null;
        foreach (Node m in cn.Members.Iter())
        {
            if (m is MethodDefinition md && md.MemberKind == ClassMemberKind.Constructor)
            {
                ctorDef = md;
            }
        }

        FunctionCode ctorCode;
        if (ctorDef is not null)
        {
            ctorCode = CompileFunctionBody(ctorDef.Value, className, cn.Start, cn.End);
        }
        else
        {
            ctorCode = SyntheticConstructor(className, hasHeritage, cn);
        }

        ctorCode.IsClassMember = true;
        ClassMemberInfo[]? memberInfo = HostMembers(cn);
        if (cn.HostData is not null || memberInfo is not null)
        {
            // The class's own data stands for the constructor; the explicit constructor's function node does not report separately.
            ctorCode.Host = new HostInfo { Data = cn.HostData, Members = memberInfo };
        }

        _f.Funcs.Add(ctorCode);
        SetSpan(cn);
        if (cn.SuperClass is not null and not (NumberLiteral or StringLiteral or BooleanLiteral or BigIntLiteral or NullLiteral))
        {
            _f.CurP = cn.SuperClass.Start;
        }

        Emit(Op.NewClass, _f.Funcs.Count - 1, hasHeritage ? 1 : 0);
        int tProto = NewTemp();
        int tCtor = NewTemp();
        Emit(Op.StoreLocal, tProto);
        if (namedByArgument)
        {
            Emit(Op.SetFnNameArg);
        }
        else if (namedByKey)
        {
            Emit(Op.SetFnNameKey, 0);
        }

        Emit(Op.StoreLocal, tCtor);

        var staticTasks = new List<(bool IsBlock, int KeyTemp, int InitTemp, int Flags)>();
        foreach (Node m in cn.Members.Iter())
        {
            switch (m)
            {
                case MethodDefinition md when md.MemberKind != ClassMemberKind.Constructor:
                    {
                        int kind = md.MemberKind == ClassMemberKind.Get ? 2 : md.MemberKind == ClassMemberKind.Set ? 4 : 0;
                        if (md.Key is PrivateIdentifier pi)
                        {
                            Emit(Op.LoadLocal, tCtor);
                            LoadPrivateName(pi.Name);
                            _nameHint = (kind == 2 ? "get " : kind == 4 ? "set " : "") + "#" + pi.Name;
                            CompileClosure(md.Value);
                            Emit(Op.AddPrivateMethod, kind | (md.IsStatic ? 1 : 0));
                        }
                        else
                        {
                            Emit(Op.LoadLocal, md.IsStatic ? tCtor : tProto);
                            string? name = StaticKeyName(md.Key, md.Computed);
                            MethodCommon(md.Key, md.Computed, name, md.Value, kind);
                            Emit(Op.Pop);
                        }

                        break;
                    }

                case PropertyDefinition pd:
                    {
                        int flags = (pd.IsStatic ? 1 : 0) | (pd.Key is PrivateIdentifier ? 2 : 0) | (pd.Value is not null ? 4 : 0);
                        int tKey = pd.IsStatic ? NewTemp() : -1;
                        int tInit = pd.IsStatic ? NewTemp() : -1;
                        if (!pd.IsStatic)
                        {
                            Emit(Op.LoadLocal, tCtor);
                        }

                        string? fname = null;
                        if (pd.Key is PrivateIdentifier pk)
                        {
                            LoadPrivateName(pk.Name);
                            fname = "#" + pk.Name;
                        }
                        else
                        {
                            fname = StaticKeyName(pd.Key, pd.Computed);
                            if (fname is not null)
                            {
                                PushString(fname);
                            }
                            else
                            {
                                Expr(pd.Key);
                                Emit(Op.ToPropKey);
                            }
                        }

                        if (fname is null && pd.Value is not null && IsAnonymousFunctionDefinition(pd.Value))
                        {
                            flags |= 8; // the key, known only when the class is defined, names the value
                        }

                        if (pd.IsStatic)
                        {
                            Emit(Op.StoreLocal, tKey);
                        }

                        if (pd.Value is not null)
                        {
                            FunctionCode init = CompileFieldInit(pd, fname);
                            _f.Funcs.Add(init);
                            Emit(Op.MakeClosure, _f.Funcs.Count - 1);
                        }
                        else
                        {
                            Emit(Op.PushUndef);
                        }

                        if (pd.IsStatic)
                        {
                            Emit(Op.StoreLocal, tInit);
                            staticTasks.Add((false, tKey, tInit, flags));
                        }
                        else
                        {
                            Emit(Op.DefineClassField, flags);
                        }

                        break;
                    }

                case StaticBlock sb:
                    {
                        FunctionCode blk = CompileStaticBlock(sb);
                        _f.Funcs.Add(blk);
                        Emit(Op.MakeClosure, _f.Funcs.Count - 1);
                        int tFn = NewTemp();
                        Emit(Op.StoreLocal, tFn);
                        staticTasks.Add((true, -1, tFn, 0));
                        break;
                    }
            }
        }

        if (cn.Id is not null)
        {
            Emit(Op.LoadLocal, tCtor);
            InitIdent(cn.Id.Name);
        }

        foreach ((bool isBlock, int keyTemp, int initTemp, int flags) in staticTasks)
        {
            Emit(Op.LoadLocal, tCtor);
            if (isBlock)
            {
                Emit(Op.LoadLocal, initTemp);
                Emit(Op.RunStaticBlock);
            }
            else
            {
                Emit(Op.LoadLocal, keyTemp);
                Emit(Op.LoadLocal, initTemp);
                Emit(Op.DefineClassField, flags);
                FreeTemp(keyTemp);
            }

            FreeTemp(initTemp);
        }

        Emit(Op.LoadLocal, tCtor);
        FreeTemp(tProto);
        FreeTemp(tCtor);
        if (cs is not null)
        {
            PopControl(scopeCtl);
        }

        LeaveScope(cs);
        _f.Strict = outerStrict;
        if (!outerStrict)
        {
            ThrowOnFailedWrites(firstOp);
        }
    }

    /// <summary>The host data of a built class's methods and fields (those that carry any), for <c>JsRealm.TryGetClassMembers</c>; null when none does.</summary>
    private static ClassMemberInfo[]? HostMembers(ClassNode cn)
    {
        List<ClassMemberInfo>? list = null;
        foreach (Node m in cn.Members.Iter())
        {
            switch (m)
            {
                case MethodDefinition { MemberKind: not ClassMemberKind.Constructor, Value.HostData: { } data } md:
                    (list ??= []).Add(new ClassMemberInfo(MemberName(md.Key, md.Computed), md.Key is PrivateIdentifier, md.IsStatic, md.MemberKind == ClassMemberKind.Get ? ClassMemberInfoKind.Getter : md.MemberKind == ClassMemberKind.Set ? ClassMemberInfoKind.Setter : ClassMemberInfoKind.Method, data));
                    break;
                case PropertyDefinition { HostData: { } fieldData } pd:
                    (list ??= []).Add(new ClassMemberInfo(MemberName(pd.Key, pd.Computed), pd.Key is PrivateIdentifier, pd.IsStatic, ClassMemberInfoKind.Field, fieldData));
                    break;
            }
        }

        return list?.ToArray();
    }

    private static string? MemberName(Node key, bool computed) => key is PrivateIdentifier pi ? "#" + pi.Name : StaticKeyName(key, computed);

    private FunctionCode SyntheticConstructor(string name, bool derived, ClassNode cn)
    {
        FnState outerF = _f;
        var f = new FnState(_fnPool) { EnclosingKind = EffectiveKind(outerF), Strict = true, Kind = derived ? FunctionKind.DerivedConstructor : FunctionKind.ClassConstructor };
        _f = f;
        SetSpan(cn.Start, cn.End);
        if (derived)
        {
            Emit(Op.SuperCall, -1);
            Emit(Op.Pop);
        }

        Emit(Op.ReturnUndef);
        FunctionCode code = Finish(f, name, 0, cn.Start, cn.End);
        _f = outerF;
        return code;
    }

    private FunctionCode CompileFieldInit(PropertyDefinition pd, string? name)
    {
        FnState outerF = _f;
        CScope? outerScope = _scope;
        var f = new FnState(_fnPool) { EnclosingKind = EffectiveKind(outerF), Strict = true, Kind = FunctionKind.FieldInit, InClassFieldInit = true };
        _f = f;
        SetSpan(pd.Value!);
        CScope? cs = EnterScope(pd.Scope, true, null, pd.Scope?.ContainsDirectEval ?? false);
        if (name is not null)
        {
            ExprNamed(pd.Value!, name);
        }
        else
        {
            _classNamedByArgument = pd.Value is ClassNode { Id: null };
            Expr(pd.Value!);
        }

        Emit(Op.Return);
        FunctionCode code = Finish(f, name ?? "", 0, pd.Value!.Start, pd.Value.End);
        _f = outerF;
        _scope = outerScope;
        _ = cs;
        return code;
    }

    private FunctionCode CompileStaticBlock(StaticBlock sb)
    {
        FnState outerF = _f;
        CScope? outerScope = _scope;
        var f = new FnState(_fnPool) { EnclosingKind = EffectiveKind(outerF), Strict = true, Kind = FunctionKind.StaticBlock };
        _f = f;
        SetSpan(sb);
        EnterScope(sb.Scope, true, null, sb.Scope.ContainsDirectEval);
        var body = sb.Body;
        HoistFunctions(body);
        Statements(body);
        Emit(Op.ReturnUndef);
        FunctionCode code = Finish(f, "", 0, sb.Start, sb.End);
        _f = outerF;
        _scope = outerScope;
        return code;
    }

    // ---- scripts, eval, modules -----------------------------------------------------------------

    private static GlobalDeclsView CollectDecls(Scope scope)
    {
        var d = new GlobalDeclsView();
        foreach (Binding b in scope.Bindings.Iter())
        {
            switch (b.Kind)
            {
                case BindingKind.Var:
                    d.AddVar(b.Name);
                    break;
                case BindingKind.Function:
                    d.AddFunction(b.Name);
                    break;
                case BindingKind.AnnexBFunctionVar:
                    d.AddAnnexB(b.Name);
                    break;
                case BindingKind.Let:
                case BindingKind.Class:
                    d.AddLexical(b.Name, false);
                    break;
                case BindingKind.Const:
                    d.AddLexical(b.Name, true);
                    break;
            }
        }

        return d;
    }

    private static IEnumerable<FunctionDeclaration> TopLevelFunctions(IEnumerable<Node> body)
    {
        foreach (Node st in body)
        {
            Node cur = st;
            while (cur is LabeledStatement l)
            {
                cur = l.Body;
            }

            if (cur is FunctionDeclaration fd)
            {
                yield return fd;
            }
        }
    }

    private FunctionCode RunScript(Syntax.Program program)
    {
        var f = new FnState(_fnPool) { Strict = program.IsStrict, Kind = FunctionKind.Script, CompletionTemp = 0, NumLocals = 1 };
        _f = f;
        _scope = null;
        SetSpan(program.Start, Math.Max(program.Start, Math.Min(program.End, program.Start)));
        Emit(Op.PushUndef);
        Emit(Op.StoreLocal, 0);
        GlobalDeclsView d = CollectDecls(program.Scope);
        Emit(Op.DeclareGlobals, AddTable(d));
        foreach (FunctionDeclaration fd in TopLevelFunctions(program.Body))
        {
            CompileClosure(fd.Function);
            Emit(Op.DefineGlobalFunction, NameConst(fd.Function.Id!.Name));
        }

        Statements(program.Body);
        Emit(Op.LoadLocal, 0);
        Emit(Op.Return);
        FunctionCode code = Finish(f, "", 0, program.Start, program.End);
        return code;
    }

    /// <summary>
    /// An async script cell (a REPL cell): the statements run as the body of an async function, but their top-level declarations are the global
    /// environment's, as a script's are. The script part declares them (16.1.7 GlobalDeclarationInstantiation, with its redeclaration errors)
    /// and defines the top-level functions, then returns the async body, which the caller runs; its promise settles with the completion value.
    /// </summary>
    private FunctionCode RunCell(Syntax.Program program, FunctionNode body)
    {
        var f = new FnState(_fnPool) { Strict = body.IsStrict, Kind = FunctionKind.Script };
        _f = f;
        _scope = null;
        SetSpan(program.Start, program.Start);
        GlobalDeclsView d = CollectDecls(body.Scope);
        Emit(Op.DeclareGlobals, AddTable(d));
        foreach (FunctionDeclaration fd in TopLevelFunctions(((BlockStatement)body.Body).Body))
        {
            CompileClosure(fd.Function);
            Emit(Op.DefineGlobalFunction, NameConst(fd.Function.Id!.Name));
        }

        _cellBody = true;
        CompileClosure(body);
        Emit(Op.Return);
        return Finish(f, "", 0, program.Start, program.End);
    }

    private FunctionCode RunEval(Syntax.Program program, bool direct)
    {
        var f = new FnState(_fnPool) { Strict = program.IsStrict, Kind = FunctionKind.Eval, CompletionTemp = 0, NumLocals = 1 };
        _f = f;
        _scope = null;
        _unknownParent = true;
        SetSpan(program.Start, program.Start);
        Emit(Op.PushUndef);
        Emit(Op.StoreLocal, 0);
        GlobalDeclsView d = CollectDecls(program.Scope);
        CScope? cs;
        if (program.IsStrict)
        {
            cs = EnterScope(program.Scope, true, null, true);
        }
        else
        {
            // Sloppy eval: var and function declarations go to the caller's variable environment (19.2.1.3 EvalDeclarationInstantiation).
            cs = EnterEvalLexicalScope(program.Scope);
            // B = 1 when the eval code has a lexical environment of its own, which the var/let conflict walk must skip.
            Emit(Op.DeclareEvalVar, AddTable(d), cs is null ? 0 : 1);
        }

        foreach (FunctionDeclaration fd in TopLevelFunctions(program.Body))
        {
            CompileClosure(fd.Function);
            if (program.IsStrict)
            {
                InitIdent(fd.Function.Id!.Name);
            }
            else
            {
                Emit(Op.StoreDyn, NameConst(fd.Function.Id!.Name), 0);
            }
        }

        Statements(program.Body);
        Emit(Op.LoadLocal, 0);
        Emit(Op.Return);
        _ = cs;
        return Finish(f, "", 0, program.Start, program.End);
    }

    /// <summary>The environment for the lexical declarations of sloppy eval code.</summary>
    private CScope? EnterEvalLexicalScope(Scope scope)
    {
        var names = new List<string>();
        var kinds = new List<byte>();
        foreach (Binding b in scope.Bindings.Iter())
        {
            if (b.Kind is BindingKind.Let or BindingKind.Const or BindingKind.Class)
            {
                names.Add(b.Name);
                kinds.Add(b.Kind == BindingKind.Const ? ScopeInfo.KConst : ScopeInfo.KLet);
            }
        }

        if (names.Count == 0)
        {
            return null;
        }

        var info = new ScopeInfo { Names = [.. names], Kinds = [.. kinds], Template = new JsValue[names.Count], ChargeAtCreate = ChargeScopesAtCreate };
        for (int i = 0; i < names.Count; i++)
        {
            info.Template[i] = JsValue.Tdz;
        }

        var cs = new CScope { Parent = null, Info = info, Slots = new Dictionary<string, int>() };
        for (int i = 0; i < names.Count; i++)
        {
            cs.Slots[names[i]] = i;
        }

        _f.Scopes.Add(info);
        _scope = cs;
        Emit(Op.PushScope, _f.Scopes.Count - 1);
        return cs;
    }

    private FunctionCode RunModule(Syntax.Program program, string moduleId)
    {
        var f = new FnState(_fnPool) { Strict = true, Kind = FunctionKind.Module };
        _f = f;
        _scope = null;
        SetSpan(program.Start, program.Start);
        var extra = new List<string>();
        foreach (Node st in program.Body.Iter())
        {
            if (st is ExportDefaultDeclaration)
            {
                extra.Add("*default*");
                break;
            }
        }

        CScope? top = EnterScope(program.Scope, true, extra, true);
        HoistFunctions([.. ModuleDeclarations(program.Body)]);
        Emit(Op.GenStart);
        bool usingAsync = false;
        bool anyUsing = false;
        foreach (Node st in program.Body.Iter())
        {
            if (st is VariableDeclaration { DeclarationKind: VarKind.Using or VarKind.AwaitUsing } ud)
            {
                anyUsing = true;
                usingAsync |= ud.DeclarationKind == VarKind.AwaitUsing;
            }
        }

        // 16.2.1.5.3.4: the resources of the module's using declarations are disposed when its body ends.
        DisposeRegion? region = anyUsing ? BeginDispose(usingAsync) : null;
        foreach (Node st in program.Body.Iter())
        {
            ModuleItem(st);
        }

        if (region is not null)
        {
            EndDispose(region, (program.End, program.End));
        }

        Emit(Op.ReturnUndef);
        f.IsAsync = f.HasAwait;
        FunctionCode code = Finish(f, "", 0, program.Start, program.End);
        code.ModuleId = moduleId;
        code.FuncScope = top!.Info;
        return code;
    }

    private static IEnumerable<Node> ModuleDeclarations(IEnumerable<Node> body)
    {
        foreach (Node st in body)
        {
            switch (st)
            {
                case ExportNamedDeclaration { Declaration: FunctionDeclaration fd }:
                    yield return fd;
                    break;
                case ExportDefaultDeclaration { Declaration: FunctionDeclaration fd2 }:
                    yield return fd2;
                    break;
                default:
                    yield return st;
                    break;
            }
        }
    }

    private void ModuleItem(Node st)
    {
        switch (st)
        {
            case ImportDeclaration:
            case ExportAllDeclaration:
                break;
            case ExportNamedDeclaration en:
                if (en.Declaration is not null && en.Declaration is not FunctionDeclaration)
                {
                    Stmt(en.Declaration);
                }

                break;
            case ExportDefaultDeclaration ed:
                switch (ed.Declaration)
                {
                    case FunctionDeclaration:
                        break;
                    case ClassDeclaration cd:
                        if (cd.Class.Id is null)
                        {
                            _nameHint = "default";
                        }

                        ClassExpr(cd.Class);
                        InitIdent(cd.Class.Id?.Name ?? "*default*");
                        if (cd.Class.Id is null)
                        {
                            // anonymous default class: bound as "default"
                        }

                        break;
                    default:
                        ExprNamed(ed.Declaration, "default");
                        InitIdent("*default*");
                        break;
                }

                break;
            default:
                Stmt(st);
                break;
        }
    }
}

/// <summary>The global declarations of a script or eval body, as the declaration-instantiation ops consume them.</summary>
internal sealed class GlobalDeclsView
{
    // Most scripts declare nothing at the top level, so the lists start as shared empty ones and are replaced by the first Add*.
    private static readonly List<string> NoNames = [];
    private static readonly List<(string Name, bool IsConst)> NoLexicals = [];

    internal List<string> Vars = NoNames;
    internal List<string> AnnexB = NoNames;
    internal List<string> Functions = NoNames;
    internal List<(string Name, bool IsConst)> Lexicals = NoLexicals;

    internal void AddVar(string name) => (ReferenceEquals(Vars, NoNames) ? Vars = [] : Vars).Add(name);

    internal void AddFunction(string name) => (ReferenceEquals(Functions, NoNames) ? Functions = [] : Functions).Add(name);

    internal void AddAnnexB(string name) => (ReferenceEquals(AnnexB, NoNames) ? AnnexB = [] : AnnexB).Add(name);

    internal void AddLexical(string name, bool isConst) => (ReferenceEquals(Lexicals, NoLexicals) ? Lexicals = [] : Lexicals).Add((name, isConst));

    internal bool IsEmpty => Vars.Count == 0 && AnnexB.Count == 0 && Functions.Count == 0 && Lexicals.Count == 0;
}
