using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    private readonly List<(string? Label, List<Flow> Flows, bool IsLoop)> _breakTargets = [];

    /// <summary>Checks every body in the file (bindings already exist).</summary>
    /// <summary>A JavaScript module: it is never type checked, and every name imported from it is <c>any</c>.</summary>
    internal bool IsUntyped { get; init; }

    /// <summary>A body that may <c>return</c>, as an async function body does.</summary>
    internal bool AllowsReturn { get; init; }

    private readonly Dictionary<string, Sym> _untyped = [];

    /// <summary>Loads what this module statically imports without checking anything.</summary>
    private void LoadImports()
    {
        foreach (var s in File.Statements)
        {
            string? specifier = s switch
            {
                ImportDeclaration { IsTypeOnly: false } i => i.Source,
                ExportAllDeclaration { IsTypeOnly: false } a => a.Source,
                ExportNamedDeclaration { IsTypeOnly: false } n => n.Source,
                _ => null,
            };
            if (specifier is not null)
            {
                Session.LoadFrom(Path, specifier);
            }
        }

        // what a TypeScript parser makes of a JavaScript file is not reported: the engine judges that file
        if (!IsUntyped)
        {
            _diags.AddRange(File.Diagnostics);
        }
    }

    public void CheckFile()
    {
        if (IsUntyped || !Session.TypeCheck)
        {
            LoadImports();
            return;
        }

        if (File.HasErrors || IsLib)
        {
            _diags.InsertRange(0, File.Diagnostics);
            return;
        }

        _diags.InsertRange(0, File.Diagnostics);
        DeclareGlobalThis();
        Run(_ctx with { Scope = ModuleScope, Flow = Flow.Empty() }, () =>
        {
            CheckStatements(File.Statements);
            RunSelfChecks();
            return 0;
        });
        ReportCapturedReads();
    }

    private void CheckStatements(IEnumerable<Statement> statements)
    {
        foreach (var s in statements)
        {
            CheckStatement(s);
        }
    }

    private Flow RunBranch(Flow start, Statement s)
    {
        var f = start.Clone();
        f.Assigned.Clear();
        var saved = _ctx;
        _ctx = _ctx with { Flow = f };
        try
        {
            CheckStatement(s);
        }
        finally
        {
            _ctx = saved;
        }

        foreach (var k in f.Assigned)
        {
            saved.Flow.Assigned.Add(k);
        }

        return f;
    }

    private void SetFlow(Flow f) => _ctx.Flow.CopyFrom(f);

    private void CheckStatement(Statement s)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        try
        {
            CheckStatementCore(s);
        }
        catch (Exception) when (Session.NoteFault(s.Span, Path))
        {
            throw; // unreachable: NoteFault is only a filter that remembers the innermost statement the exception passed through
        }
    }

    private void CheckStatementCore(Statement s)
    {
        if (_ctx.Flow.Unreachable && s is not (FunctionDeclaration or ClassDeclaration or InterfaceDeclaration or TypeAliasDeclaration or EnumDeclaration or EmptyStatement))
        {
            // unreachable code is still checked (so errors in it are found) but with a flow that has no narrowing
        }

        switch (s)
        {
            case ExpressionStatement es:
                {
                    var t = CheckExpr(es.Expression, null);
                    if (Unparen(es.Expression) is CallExpression call)
                    {
                        ApplyAssertion(call);
                        if (t.Kind == TypeKind.Never)
                        {
                            _ctx.Flow.Unreachable = true;
                        }
                    }

                    break;
                }

            case VariableStatement vs:
                CheckVariableStatement(vs);
                break;
            case FunctionDeclaration fd:
                if (fd.Body is not null)
                {
                    CheckFunctionBody(FunctionInfoOf(fd));
                }
                else if (fd.Name is not null)
                {
                    ModuleScope.LookupValue(fd.Name.Name)?.GetValueType();
                }

                break;
            case ClassDeclaration cd:
                {
                    var sym = cd.Name is null ? null : CurrentScope.LookupAny(cd.Name.Name);
                    TypeSymbol? decl = sym?.GetDeclaredType();
                    if (decl is null && cd.Name is null && ExportMap.TryGetValue("default", out var ds))
                    {
                        decl = ds.GetDeclaredType();
                    }

                    if (decl is not null && _classStates.TryGetValue(decl, out var st))
                    {
                        CheckClassBody(st);
                    }

                    break;
                }

            case InterfaceDeclaration id:
                {
                    var t = CurrentScope.LookupType(id.Name.Name)?.GetDeclaredType();
                    if (t is not null)
                    {
                        CheckInterface(t);
                    }

                    break;
                }

            case TypeAliasDeclaration ta:
                {
                    var sym = CurrentScope.LookupType(ta.Name.Name);
                    if (sym?.Alias is { } alias)
                    {
                        AliasBody(alias);
                    }

                    break;
                }

            case EnumDeclaration ed:
                CurrentScope.LookupType(ed.Name.Name)?.GetDeclaredType();
                break;
            case ImportDeclaration imp:
                CheckImport(imp);
                break;
            case ExportNamedDeclaration en:
                CheckExportNamed(en);
                break;
            case ExportAllDeclaration ea:
                if (Session.LoadFrom(Path, ea.Source) is null)
                {
                    Err("TS2307", $"Cannot find module '{ea.Source}' or its corresponding type declarations.", ea);
                }

                break;
            case ExportDefaultExpression:
                if (ExportMap.TryGetValue("default", out var dsym))
                {
                    dsym.GetValueType();
                }

                break;
            case Block b:
                {
                    var scope = NewScope();
                    InScope(scope, () =>
                    {
                        BindStatements(b.Statements, scope, topLevel: false);
                        CheckStatements(b.Statements);
                        return 0;
                    });
                    break;
                }

            case IfStatement i:
                {
                    CheckExpr(i.Test, null);
                    var tf = NarrowCondition(i.Test, true, _ctx.Flow);
                    var ff = NarrowCondition(i.Test, false, _ctx.Flow);
                    var thenEnd = RunBranch(tf, i.Consequent);
                    var elseEnd = i.Alternate is null ? ff.Clone() : RunBranch(ff, i.Alternate);
                    SetFlow(Flow.Join(thenEnd, elseEnd, Store));
                    break;
                }

            case WhileStatement w:
                {
                    var loop = EnterLoop(w);
                    InvalidateAssignedIn(w);
                    CheckExpr(w.Test, null);
                    var body = NarrowCondition(w.Test, true, _ctx.Flow);
                    var breaks = PushBreak(null, true);
                    var bodyEnd = RunBranch(body, w.Body);
                    PopBreak();
                    var exit = NarrowCondition(w.Test, false, _ctx.Flow);
                    foreach (var bf in breaks)
                    {
                        exit = Flow.Join(exit, bf, Store);
                    }

                    LeaveLoop(loop, exit, bodyEnd);
                    SetFlow(exit);
                    break;
                }

            case DoWhileStatement dw:
                {
                    var loop = EnterLoop(dw);
                    InvalidateAssignedIn(dw);
                    var breaks = PushBreak(null, true);
                    var end = RunBranch(_ctx.Flow, dw.Body);
                    PopBreak();
                    SetFlow(end.Unreachable ? _ctx.Flow : end);
                    CheckExpr(dw.Test, null);
                    var exit = NarrowCondition(dw.Test, false, _ctx.Flow);
                    foreach (var bf in breaks)
                    {
                        exit = Flow.Join(exit, bf, Store);
                    }

                    LeaveLoop(loop, exit, end);
                    SetFlow(exit);
                    break;
                }

            case ForStatement f:
                {
                    var scope = NewScope();
                    InScope(scope, () =>
                    {
                        if (f.Init is VariableDeclarationList vl)
                        {
                            if (vl.Kind != VariableKind.Var)
                            {
                                BindVariableDeclarators(vl, scope, null, false);
                            }

                            CheckDeclarators(vl);
                        }
                        else if (f.Init is Expression ie)
                        {
                            CheckExpr(ie, null);
                        }

                        var loop = EnterLoop(f);
                        InvalidateAssignedIn(f);
                        Flow body = _ctx.Flow;
                        if (f.Test is not null)
                        {
                            CheckExpr(f.Test, null);
                            body = NarrowCondition(f.Test, true, _ctx.Flow);
                        }

                        var breaks = PushBreak(null, true);
                        var bodyEnd = RunBranch(body, f.Body);
                        PopBreak();
                        if (f.Update is not null)
                        {
                            var upd = body.Clone();
                            var saved = _ctx;
                            _ctx = _ctx with { Flow = upd };
                            try { CheckExpr(f.Update, null); } finally { _ctx = saved; }
                        }

                        var exit = f.Test is null ? Unreachable(_ctx.Flow) : NarrowCondition(f.Test, false, _ctx.Flow);
                        foreach (var bf in breaks)
                        {
                            exit = Flow.Join(exit, bf, Store);
                        }

                        LeaveLoop(loop, exit, bodyEnd);
                        SetFlow(exit);
                        return 0;
                    });
                    break;
                }

            case ForInStatement fi:
                CheckForInOf(fi.Left, fi.Right, fi.Body, isOf: false, isAwait: false, fi);
                break;
            case ForOfStatement fo:
                CheckForInOf(fo.Left, fo.Right, fo.Body, isOf: true, fo.IsAwait, fo);
                break;
            case ReturnStatement r:
                CheckReturn(r);
                _ctx.Flow.Unreachable = true;
                break;
            case ThrowStatement th:
                CheckExpr(th.Argument, null);
                _ctx.Flow.Unreachable = true;
                break;
            case BreakStatement br:
                {
                    var target = _breakTargets.LastOrDefault(t => br.Label is null ? true : t.Label == br.Label.Name);
                    target.Flows?.Add(_ctx.Flow.Clone());
                    if (target.Flows is null)
                    {
                        Err("TS1105", "A 'break' statement can only be used within an enclosing iteration or switch statement.", br);
                    }

                    _ctx.Flow.Unreachable = true;
                    break;
                }

            case ContinueStatement co:
                if (!_breakTargets.Any(t => t.IsLoop))
                {
                    Err("TS1104", "A 'continue' statement can only be used within an enclosing iteration statement.", co);
                }

                _continueFlows.Add(_ctx.Flow.Clone());
                _ctx.Flow.Unreachable = true;
                break;
            case TryStatement tr:
                CheckTry(tr);
                break;
            case SwitchStatement sw:
                CheckSwitch(sw);
                break;
            case LabeledStatement ls:
                {
                    var breaks = PushBreak(ls.Label.Name, ls.Body is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement);
                    var end = RunBranch(_ctx.Flow, ls.Body);
                    PopBreak();
                    var exit = end;
                    foreach (var bf in breaks)
                    {
                        exit = Flow.Join(exit, bf, Store);
                    }

                    SetFlow(exit);
                    break;
                }

            case WithStatement w2:
                Unsupported("`with` statements", w2);
                break;
            case NamespaceDeclaration ns:
                CheckNamespace(ns);
                break;
            case ImportAliasDeclaration ia:
                CheckImportAlias(ia);
                break;
            case ExportAssignment xa:
                CheckExpr(xa.Expression is Identifier xi && CurrentScope.LookupAny(xi.Name) is not null ? new ErrorExpression { Span = xi.Span } : xa.Expression, null);
                break;
            case EmptyStatement or DebuggerStatement or NamespaceExportDeclaration:
                break;
        }
    }

    private List<Flow> PushBreak(string? label, bool isLoop)
    {
        var flows = new List<Flow>();
        _breakTargets.Add((label, flows, isLoop));
        return flows;
    }

    private void PopBreak() => _breakTargets.RemoveAt(_breakTargets.Count - 1);

    private void CheckVariableStatement(VariableStatement vs)
    {
        CheckDeclarators(vs.List);
        foreach (var d in vs.List.Declarations)
        {
            foreach (var dec in vs.Decorators)
            {
                CheckDecorator(dec);
            }

            _ = d;
        }
    }

    private void CheckDeclarators(VariableDeclarationList list)
    {
        foreach (var d in list.Declarations)
        {
            foreach (var n in PatternNames(d.Name))
            {
                var sym = CurrentScope.LookupAny(n.Name);
                if (sym is null)
                {
                    continue;
                }

                sym.DeclFlow = _ctx.Flow;
                var t = sym.GetValueType();
                if (list.Kind is VariableKind.Using or VariableKind.AwaitUsing)
                {
                    if (t is not null && d.Initializer is not null)
                    {
                        CheckDisposable(d, t, list.Kind == VariableKind.AwaitUsing);
                    }
                    else if (d.Initializer is null)
                    {
                        Err("TS1155", "'using' declarations must be initialized.", d.Span);
                    }

                    if (IsCell && CurrentScope == ModuleScope)
                    {
                        Err("TS1156", "'using' declarations are not allowed at the top level of a cell; put it in a block or a function.", d.Span);
                    }
                }

                if (sym.Auto != AutoKind.None)
                {
                    DeclareEvolving(sym, d);
                    continue;
                }

                // `const x: A | B = v` narrows `x` to the assigned member
                if (t is not null && d.Type is not null && d.Initializer is not null && d.Name is Identifier && t.Kind == TypeKind.Union)
                {
                    var it = Speculate(() => CheckExpr(d.Initializer, t));
                    var nar = NarrowByAssignment(t, it);
                    if (!ReferenceEquals(nar, t))
                    {
                        _ctx.Flow.Set(SymKey(sym), nar, list.Kind is not (VariableKind.Var or VariableKind.Let));
                    }
                }
            }

            if (d.Initializer is not null && d.Name is ObjectBindingPattern or ArrayBindingPattern && d.Type is null)
            {
                // the initializer was checked through the declarator type
            }
        }
    }

    private void CheckForInOf(Node left, Expression right, Statement body, bool isOf, bool isAwait, Node at)
    {
        var scope = NewScope();
        InScope(scope, () =>
        {
            var rt = CheckExpr(right, null);
            TypeSymbol elem;
            if (isOf)
            {
                var e = rt.Kind == TypeKind.Any || rt.IsError ? rt : Store.IterationElementType(rt, isAwait);
                if (e is null && isAwait)
                {
                    e = Store.IterationElementType(rt, false) is { } sync ? Store.Awaited(sync) : null;
                }

                if (e is null)
                {
                    Err("TS2488", $"Type '{rt}' must have a '[Symbol.iterator]()' method that returns an iterator.", right);
                    e = Store.Error;
                }

                elem = e;
            }
            else
            {
                // over a type that is not yet known, the keys are its keys
                elem = rt.IsGeneric && rt.Kind is TypeKind.TypeParameter or TypeKind.Mapped ? Store.Intersection([Store.KeyOf(rt), Store.String]) : Store.String;
                if (rt.Kind is TypeKind.Null or TypeKind.Undefined || rt.Kind is TypeKind.String or TypeKind.Number)
                {
                    Err("TS2407", "The right-hand side of a 'for...in' statement must be of type 'any', an object type or a type parameter.", right);
                }
            }

            if (left is VariableDeclarationList vl)
            {
                var d = vl.Declarations[0];
                if (vl.Kind != VariableKind.Var)
                {
                    var holder = d;
                    BindPattern(d.Name, () => elem, scope, vl.Kind, null, false, holder);
                }
                else
                {
                    foreach (var n in PatternNames(d.Name))
                    {
                        var sym = CurrentScope.LookupAny(n.Name);
                        if (sym is not null) { sym.Auto = AutoKind.None; }

                        sym?.SetValueType(elem);
                    }
                }

                foreach (var n in PatternNames(d.Name))
                {
                    scope.LookupValue(n.Name)?.GetValueType();
                    if (vl.Kind == VariableKind.Var)
                    {
                        CurrentScope.LookupValue(n.Name)?.GetValueType();
                    }
                }
            }
            else if (left is Expression le)
            {
                CheckWriteTarget(le, elem, right);
            }

            var loop = EnterLoop(at);
            InvalidateAssignedIn(at);
            var breaks = PushBreak(null, true);
            var bodyEnd = RunBranch(_ctx.Flow, body);
            PopBreak();
            var exit = _ctx.Flow.Clone();
            foreach (var bf in breaks)
            {
                exit = Flow.Join(exit, bf, Store);
            }

            exit.Unreachable = _ctx.Flow.Unreachable;
            LeaveLoop(loop, exit, bodyEnd);
            SetFlow(exit);
            return 0;
        });
    }

    private void CheckReturn(ReturnStatement r)
    {
        var fn = _ctx.Fn;
        if (fn is null)
        {
            if (!AllowsReturn)
            {
                Err("TS1108", "A 'return' statement can only be used within a function body.", r);
            }

            if (r.Argument is not null)
            {
                CheckExpr(r.Argument, null);
            }

            return;
        }

        if (r.Argument is null)
        {
            fn.HasBareReturn = true;
            if (fn.DeclaredReturn is { } d0 && !fn.IsGenerator)
            {
                var exp0 = fn.IsAsync ? (Store.AwaitedElement(d0) ?? d0) : d0;
                if (!AllowsImplicitReturn(exp0))
                {
                    Err("TS2322", $"Type 'undefined' is not assignable to type '{exp0}'.", r);
                }
            }

            return;
        }

        var declared = fn.DeclaredReturn;
        TypeSymbol? expected = declared is null ? fn.ContextualReturn : (fn.IsAsync ? (Store.AwaitedElement(declared) ?? declared) : declared);
        if (fn.IsGenerator)
        {
            expected = declared?.Target is { ModulePath: "lib" } && declared.TypeArguments.Count > 1 ? declared.TypeArguments[1] : null;
        }

        fn.InReturn = declared is null;
        TypeSymbol t;
        try
        {
            t = CheckExpr(r.Argument, expected);
        }
        finally
        {
            fn.InReturn = false;
        }

        if (fn.IsConstructor)
        {
            return;
        }

        if (declared is not null)
        {
            if (expected is not null)
            {
                var actual = fn.IsAsync ? Store.Awaited(t) : t;
                CheckAssignable(actual, expected, r.Argument);
            }
        }
        else
        {
            fn.Returns.Add(fn.IsAsync ? Store.Awaited(t) : t);
        }
    }

    private void CheckTry(TryStatement tr)
    {
        var start = _ctx.Flow.Clone();
        _tryDepth++;
        int mark = _assignedInTry.Count;
        Flow tryEnd;
        try
        {
            tryEnd = RunBranch(_ctx.Flow, tr.Block);
        }
        finally
        {
            _tryDepth--;
        }

        Flow end = tryEnd;
        if (tr.Handler is { } h)
        {
            var scope = NewScope();
            var catchFlow = CatchEntry(start, mark);
            var catchEnd = InScope(scope, () =>
            {
                if (h.Param is not null)
                {
                    TypeSymbol pt = h.ParamType is not null ? ResolveType(h.ParamType) : Store.Unknown;
                    var holder = new VariableDeclarator { Name = h.Param, Span = h.Span };
                    BindPattern(h.Param, () => pt, scope, VariableKind.Let, null, false, holder);
                    foreach (var n in PatternNames(h.Param))
                    {
                        scope.Symbols[n.Name].GetValueType();
                    }
                }

                return RunBranch(catchFlow, h.Body);
            });
            end = Flow.Join(tryEnd, catchEnd, Store);
        }

        if (tr.Finalizer is { } fin)
        {
            var f2 = RunBranch(tr.Handler is null ? tryEnd : start, fin);
            if (f2.Unreachable)
            {
                end = f2;
            }
        }

        if (_tryDepth == 0)
        {
            _assignedInTry.Clear();
        }

        SetFlow(end);
    }

    private int _tryDepth;

    // what each assignment inside a try block left its reference narrowed to; null for the declared type
    private readonly List<(string Key, TypeSymbol? Type)> _assignedInTry = [];

    private void NoteAssignedInTry(string key)
    {
        if (_tryDepth > 0)
        {
            _assignedInTry.Add((key, _ctx.Flow.Narrowed.TryGetValue(key, out var t) ? t : null));
        }
    }

    /// <summary>
    /// What is known where a handler starts. The try block may have thrown anywhere, so a reference it assigns may hold what it
    /// held before or anything assigned to it, and every other narrowing still stands.
    /// </summary>
    private Flow CatchEntry(Flow start, int mark)
    {
        var entry = start.Clone();
        entry.Unreachable = false;
        var held = new Dictionary<string, List<TypeSymbol?>>(StringComparer.Ordinal);
        for (int i = mark; i < _assignedInTry.Count; i++)
        {
            var (key, type) = _assignedInTry[i];
            if (!held.TryGetValue(key, out var types))
            {
                held[key] = types = [];
            }

            types.Add(type);
        }

        foreach (var (key, types) in held)
        {
            bool narrowed = entry.Narrowed.TryGetValue(key, out var before);
            entry.Invalidate(key);
            if (narrowed && types.TrueForAll(t => t is not null))
            {
                entry.Set(key, Store.Union(types.Select(t => t!).Prepend(before!)), false);
            }
        }

        return entry;
    }

    private void CheckSwitch(SwitchStatement sw)
    {
        var dt = CheckExpr(sw.Discriminant, null);
        var breaks = PushBreak(null, false);
        var start = _ctx.Flow.Clone();
        Flow? prevEnd = null;
        bool hasDefault = false;
        var seen = new List<Expression>();
        var literals = LiteralSwitch.TryCreate(this, sw, start);
        Flow exitNoMatch = start.Clone();

        // labels with no statements of their own, narrowed together with the case they fall into
        var labels = new List<Expression>();
        for (int i = 0; i < sw.Cases.Count; i++)
        {
            var c = sw.Cases[i];
            if (c.Test is not null)
            {
                var ct = CheckExpr(c.Test, dt);
                if (!dt.IsError && !ct.IsError && !(literals?.Covers(c.Test) ?? false) && !Store.MayOverlap(Store.Regular(dt), Store.Regular(ct)) && dt.Kind != TypeKind.Any)
                {
                    Err("TS2678", $"Type '{Store.Regular(ct)}' is not comparable to type '{Store.Regular(dt)}'.", c.Test);
                }

                seen.Add(c.Test);
                if (literals is not null)
                {
                    labels.Add(c.Test);
                    if (c.Consequent.Count == 0 && i + 1 < sw.Cases.Count)
                    {
                        continue;
                    }
                }
            }
            else
            {
                hasDefault = true;
            }

            Flow entry;
            if (literals is not null)
            {
                var matched = labels.Count > 0 ? literals.Matching(labels) : null;
                labels.Clear();
                entry = c.Test is not null ? matched! : literals.Excluding(seen);
                if (c.Test is null && matched is not null)
                {
                    entry = Flow.Join(entry, matched, Store);
                }
            }
            else if (c.Test is not null)
            {
                entry = NarrowSwitchCase(sw.Discriminant, [c.Test], true, start);
                exitNoMatch = NarrowSwitchCase(sw.Discriminant, [c.Test], false, exitNoMatch);
            }
            else
            {
                entry = NarrowSwitchCase(sw.Discriminant, seen, false, start);
            }

            if (prevEnd is { Unreachable: false })
            {
                entry = Flow.Join(entry, prevEnd, Store);
            }

            var scope = NewScope();
            var end = InScope(scope, () =>
            {
                BindStatements(c.Consequent, scope, false);
                var f = entry.Clone();
                var saved = _ctx;
                _ctx = _ctx with { Flow = f };
                try
                {
                    CheckStatements(c.Consequent);
                }
                finally
                {
                    _ctx = saved;
                }

                return f;
            });
            prevEnd = end;
        }

        if (literals is not null)
        {
            exitNoMatch = literals.Excluding(seen);
        }

        PopBreak();
        var exit = Flow.JoinAll([prevEnd ?? start, .. breaks], Store);

        if (!hasDefault)
        {
            // a switch whose cases cover every value of the discriminant has no way past them
            exit = Flow.Join(exit, IsExhausted(sw.Discriminant, exitNoMatch) ? Unreachable(exitNoMatch) : exitNoMatch, Store);
        }

        SetFlow(exit);
    }

    private bool IsExhausted(Expression discriminant, Flow noMatch)
    {
        var d = Unparen(discriminant);
        var subject = d is UnaryExpression { Operator: "typeof" } u ? Unparen(u.Operand) : d;
        if (noMatch.Unreachable || RefKey(subject) is null)
        {
            return noMatch.Unreachable;
        }

        // a discriminant property narrows its object, so either may be the one with nothing left
        return TypeUnder(noMatch, subject).Kind == TypeKind.Never
            || (subject is MemberExpression m && RefKey(m.Object) is not null && TypeUnder(noMatch, m.Object).Kind == TypeKind.Never);
    }

    private Flow NarrowSwitchCase(Expression discriminant, IReadOnlyList<Expression> tests, bool assumeEq, Flow flow)
    {
        var result = flow;
        if (assumeEq)
        {
            // the case matches if any of the (fall-through) tests does
            Flow? joined = null;
            foreach (var t in tests)
            {
                var f = NarrowSwitchEq(discriminant, t, true, flow);
                joined = joined is null ? f : Flow.Join(joined, f, Store);
            }

            return joined ?? flow;
        }

        foreach (var t in tests)
        {
            result = NarrowSwitchEq(discriminant, t, false, result);
        }

        return result;
    }

    private Flow NarrowSwitchEq(Expression discriminant, Expression test, bool assumeEq, Flow flow)
    {
        var d = Unparen(discriminant);
        if (d is LiteralExpression { Kind: LiteralKind.True or LiteralKind.False } constant)
        {
            // `switch (true)` runs the first case whose condition holds
            return NarrowCondition(test, assumeEq == (constant.Kind == LiteralKind.True), flow);
        }

        var synth = new BinaryExpression { Operator = "===", Left = d, Right = test, Span = test.Span };
        if (d is UnaryExpression { Operator: "typeof" })
        {
            return NarrowEquality(synth, assumeEq, false, flow);
        }

        return NarrowEquality(synth, assumeEq, false, flow);
    }

    // ---------- loops: forget narrowings the body may undo ----------

    private void InvalidateAssignedIn(Node loop)
    {
        var names = AssignedIn(loop);
        if (names.Count == 0)
        {
            return;
        }

        var ids = new HashSet<string>();
        foreach (var n in names)
        {
            if (n == "this")
            {
                ids.Add("this");
            }
            else if (CurrentScope.LookupValue(n) is { } s)
            {
                ids.Add(SymKey(s));
            }
        }

        foreach (var k in _ctx.Flow.Narrowed.Keys.ToList())
        {
            string root = k.Contains('.', StringComparison.Ordinal) ? k[..k.IndexOf('.', StringComparison.Ordinal)] : k;
            if (ids.Contains(root))
            {
                _ctx.Flow.Narrowed.Remove(k);
                _ctx.Flow.ConstKeys.Remove(k);
            }
        }
    }

    // kept for each loop, so that loops inside loops are not read again for every one around them
    private readonly Dictionary<Node, HashSet<string>> _assignedIn = new(ReferenceEqualityComparer.Instance);

    private HashSet<string> AssignedIn(Node node)
    {
        if (!_assignedIn.TryGetValue(node, out var names))
        {
            names = [];
            CollectAssigned(node, names);
            _assignedIn[node] = names;
        }

        return names;
    }

    private void CollectAssigned(Node n, HashSet<string> names)
    {
        DeepSource.Check();
        switch (n)
        {
            case AssignmentExpression a:
                RootNames(a.Left, names);
                break;
            case UpdateExpression u:
                RootNames(u.Operand, names);
                break;
            case ForInStatement { Left: Expression fl }:
                RootNames(fl, names);
                break;
            case ForOfStatement { Left: Expression fl2 }:
                RootNames(fl2, names);
                break;
            // assignments inside closures still happen while the loop runs, so they are scanned too
        }

        SyntaxWalk.ForEachChild(n, child =>
        {
            if (child is WhileStatement or DoWhileStatement or ForStatement or ForInStatement or ForOfStatement || _assignedIn.ContainsKey(child))
            {
                names.UnionWith(AssignedIn(child));
            }
            else
            {
                CollectAssigned(child, names);
            }
        });
    }

    private static void RootNames(Expression e, HashSet<string> names, bool membersToo = true)
    {
        DeepSource.Check();
        switch (e)
        {
            case Identifier id: names.Add(id.Name); break;
            case ThisExpression: names.Add("this"); break;
            case MemberExpression m when membersToo: RootNames(m.Object, names, membersToo); break;
            case ElementAccessExpression ea when membersToo: RootNames(ea.Object, names, membersToo); break;
            case NonNullExpression nn: RootNames(nn.Expression, names, membersToo); break;
            case ParenthesizedExpression p: RootNames(p.Expression, names, membersToo); break;
            case ObjectLiteral ol:
                foreach (var pr in ol.Properties)
                {
                    if (pr is PropertyAssignment pa) { RootNames(pa.Value, names, membersToo); }
                    else if (pr is ShorthandProperty sh) { names.Add(sh.Name.Name); }
                }

                break;
            case ArrayLiteral al:
                foreach (var el in al.Elements)
                {
                    if (el is not null) { RootNames(el is SpreadElement s ? s.Expression : el, names, membersToo); }
                }

                break;
            case AssignmentExpression a2: RootNames(a2.Left, names, membersToo); break;
        }
    }

    // ---------- classes ----------

    private void CheckDecorator(Decorator d)
    {
        // a decorator is called with whatever the declaration kind supplies: parameters of an inline one are not implicit
        CheckExpr(d.Expression, Unparen(d.Expression) is ArrowFunction or FunctionExpression ? AnyFunctionType : null);
    }

    private TypeSymbol AnyFunctionType
    {
        get
        {
            var sig = new SignatureSymbol { Parameters = [new ParameterSymbol("args", Store.ArrayOf(Store.Any), isRest: true)], ReturnType = Store.Any };
            return Store.NewObject([], [sig], [], null, null, []);
        }
    }

    private void CheckClassBody(ClassState st)
    {
        var decl = st.Decl;
        decl.Resolve();
        var node = st.Node;
        var self = st.Self;
        Run(st.Ctx, () =>
        {
            foreach (var dec in node.Decorators)
            {
                CheckDecorator(dec);
            }

            Session.Universe.Extension.AskCheckClass(new ClassCheckContext((IClassLike)node, self, st.BaseInstance, Err));
            CheckDuplicateMembers((IClassLike)node);

            // members: force types and check bodies
            foreach (var m in node.Members)
            {
                switch (m)
                {
                    case PropertyDeclaration pd:
                        {
                            foreach (var dec in pd.Decorators)
                            {
                                CheckDecorator(dec);
                            }

                            if (pd.Name is ComputedPropertyName fieldKey)
                            {
                                Run(MemberCtx(st), () => { CheckKeyExpression(fieldKey); return 0; });
                            }

                            string? key = PropertyKeyName(pd.Name);
                            var sym = key is null ? null : (pd.IsStatic ? st.Static.OwnMembers : decl.OwnMembers).FirstOrDefault(x => x.Name == key);
                            sym?.Type.ToString();
                            if (pd.Type is not null && pd.Initializer is not null && sym is not null)
                            {
                                var ctx = pd.IsStatic ? StaticCtx(st) : st.Ctx;
                                Run(ctx, () =>
                                {
                                    var it = CheckExpr(pd.Initializer, sym.Type);
                                    CheckAssignable(it, pd.IsOptional ? Store.Union(sym.Type, Store.Undefined) : sym.Type, pd.Initializer);
                                    return 0;
                                });
                            }

                            break;
                        }

                    case MethodDeclaration md:
                        {
                            foreach (var dec in md.Decorators)
                            {
                                CheckDecorator(dec);
                            }

                            if (md.Name is ComputedPropertyName methodKey)
                            {
                                Run(MemberCtx(st), () => { CheckKeyExpression(methodKey); return 0; });
                            }

                            var ctx = (md.IsStatic ? StaticCtx(st) : MemberCtx(st)) with { SuperStatic = null };
                            var info = MethodInfo(md, md.IsStatic ? StaticCtx(st) : st.Ctx);
                            if (md.Body is not null)
                            {
                                CheckFunctionBody(info, ctx with { Scope = info.Scope.Parent ?? ctx.Scope }, ctx.This);
                            }

                            break;
                        }

                    case AccessorDeclaration ad:
                        {
                            if (ad.Name is ComputedPropertyName accessorKey)
                            {
                                Run(MemberCtx(st), () => { CheckKeyExpression(accessorKey); return 0; });
                            }

                            var ctx = ad.IsStatic ? StaticCtx(st) : MemberCtx(st);
                            var info = AccessorInfo(ad, ad.IsStatic ? StaticCtx(st) : st.Ctx);
                            if (ad.Body is not null)
                            {
                                CheckFunctionBody(info, ctx, ctx.This);
                            }

                            break;
                        }

                    case ConstructorDeclaration cd:
                        {
                            var info = GetCtorInfo(st, cd);
                            if (cd.Body is not null)
                            {
                                var ctx = MemberCtx(st) with { SuperStatic = st.BaseStatic };
                                CheckFunctionBody(info, ctx, ctx.This, null, isCtor: true);
                                if (st.BaseInstance is not null && !ContainsSuperCall(cd.Body))
                                {
                                    Err("TS2377", "Constructors for derived classes must contain a 'super' call.", cd);
                                }
                            }

                            break;
                        }

                    case StaticBlock sb:
                        {
                            var scope = new Scope(st.Scope, isFunction: true);
                            Run(StaticCtx(st) with { Scope = scope, Fn = new FnCtx() }, () =>
                            {
                                HoistVars(sb.Body.Statements, scope);
                                BindStatements(sb.Body.Statements, scope, false);
                                CheckStatements(sb.Body.Statements);
                                return 0;
                            });
                            break;
                        }
                }
            }

            CheckClassHeritage(st);
            return 0;
        });
    }

    private static bool ContainsSuperCall(Node n)
    {
        DeepSource.Check();
        if (n is CallExpression { Callee: SuperExpression })
        {
            return true;
        }

        if (n is FunctionExpression or ClassExpression)
        {
            return false;
        }

        bool found = false;
        SyntaxWalk.ForEachChild(n, child => found = found || ContainsSuperCall(child));
        return found;
    }

    private void CheckClassHeritage(ClassState st)
    {
        var decl = st.Decl;
        var node = st.Node;
        for (int i = 0; i < st.Implements.Count; i++)
        {
            var iface = st.Implements[i];
            if (iface.IsError)
            {
                continue;
            }

            if (!Store.IsAssignable(st.Self, iface, out string? reason))
            {
                Err("TS2420", $"Class '{decl.Name}' incorrectly implements interface '{iface}'." + (reason is null ? "" : "\n  " + reason.Replace("\n", "\n  ", StringComparison.Ordinal)), node.Implements[i]);
            }
        }

        if (st.BaseInstance is { } bi)
        {
            foreach (var m in decl.OwnMembers)
            {
                var bm = Store.FindProperty(bi, m.Name);
                if (bm is null || m.IsPrivateName || bm.Access == AccessLevel.Private)
                {
                    continue;
                }

                var mt = m.IsOptional ? Store.Union(m.Type, Store.Undefined) : m.Type;
                var bt = bm.IsOptional ? Store.Union(bm.Type, Store.Undefined) : bm.Type;
                if (!Store.IsAssignable(mt, bt, out string? why))
                {
                    Err("TS2416", $"Property '{m.Name}' in type '{decl.Name}' is not assignable to the same property in base type '{bi}'.\n  Type '{mt}' is not assignable to type '{bt}'." + (why is null ? "" : ""), m.Span);
                }
            }

            if (!decl.IsAbstract)
            {
                foreach (var kv in Store.AllMembersOf(bi))
                {
                    if (kv.Value.IsAbstract)
                    {
                        var impl = Store.AllMembersOf(decl).GetValueOrDefault(kv.Key);
                        if (impl is null || impl.IsAbstract)
                        {
                            Err("TS2515", $"Non-abstract class '{decl.Name}' does not implement inherited abstract member '{kv.Key}' from class '{kv.Value.Owner?.Declaration.Name}'.", node is ClassDeclaration { Name: { } cn } ? cn.Span : ((Node)node).Span);
                        }
                    }
                }
            }
        }
    }

    private void CheckInterface(TypeSymbol t)
    {
        t.Resolve();
        foreach (var m in t.OwnMembers)
        {
            m.Type.ToString();
        }

        foreach (var b in t.BaseTypes)
        {
            if (!Store.IsAssignable(t.TypeParameters.Count > 0 ? Store.Reference(t, t.TypeParameters) : t, b, out string? reason))
            {
                Err("TS2430", $"Interface '{t.Name}' incorrectly extends interface '{b}'." + (reason is null ? "" : "\n  " + reason), t.Span);
            }
        }
    }

    // ---------- imports and exports ----------

    private void BindImport(ImportDeclaration imp, Scope scope)
    {
        string spec = imp.Source;
        Func<ModuleChecker?> module = () => Session.LoadFrom(Path, spec);
        Sym Make(Identifier local, Func<Sym?> forward, bool typeOnly)
        {
            var sym = new Sym(local.Name, SymKind.Import, this) { Decl = imp, Span = local.Span, HasValue = true, HasType = true, IsTypeOnly = typeOnly, IsReadonlyBinding = true };
            sym.ValueThunk = () => Store.Error;
            sym.TypeThunk = () => Store.Error;
            sym.ForwardThunk = forward;
            scope.Symbols[local.Name] = sym;
            return sym;
        }

        if (imp.DefaultName is not null)
        {
            Make(imp.DefaultName, () => module()?.ResolveExport("default"), imp.IsTypeOnly);
        }

        if (imp.NamespaceName is not null)
        {
            var sym = new Sym(imp.NamespaceName.Name, SymKind.Import, this) { Decl = imp, Span = imp.NamespaceName.Span, HasValue = true, IsReadonlyBinding = true };
            sym.ValueThunk = () => Store.Error;
            sym.NamespaceThunk = () => ModuleNamespaceType(module());
            sym.NamespaceModule = module;
            scope.Symbols[imp.NamespaceName.Name] = sym;
        }

        foreach (var s in imp.Named)
        {
            string imported = s.ImportedName is LiteralExpression l ? l.Value : s.Imported!.Name;
            Make(s.Local, () => module()?.ResolveExport(imported), imp.IsTypeOnly || s.IsTypeOnly);
        }
    }

    private void CheckImport(ImportDeclaration imp)
    {
        var m = Session.LoadFrom(Path, imp.Source);
        if (m is null)
        {
            Err("TS2307", $"Cannot find module '{imp.Source}' or its corresponding type declarations.", imp);
            return;
        }

        if (imp.DefaultName is not null && m.ResolveExport("default") is null)
        {
            Err("TS1192", $"Module '\"{imp.Source}\"' has no default export.", imp.DefaultName);
        }

        foreach (var s in imp.Named)
        {
            string imported = s.ImportedName is LiteralExpression l ? l.Value : s.Imported!.Name;
            if (m.ResolveExport(imported) is null)
            {
                Err("TS2305", $"Module '\"{imp.Source}\"' has no exported member '{imported}'.", s);
            }
        }
    }

    private void BindExportNamed(ExportNamedDeclaration en, Scope scope)
    {
        foreach (var spec in en.Specifiers)
        {
            string local = spec.Local is Identifier li ? li.Name : ((LiteralExpression)spec.Local).Value;
            string exported = spec.Exported is Identifier ei ? ei.Name : spec.Exported is LiteralExpression el ? el.Value : local;
            var fwd = new Sym(exported, SymKind.Import, this) { Decl = spec, Span = spec.Span, HasValue = true, HasType = true };
            fwd.ValueThunk = () => Store.Error;
            fwd.TypeThunk = () => Store.Error;
            if (en.Source is { } src)
            {
                fwd.ForwardThunk = () => Session.LoadFrom(Path, src)?.ResolveExport(local);
            }
            else
            {
                fwd.ForwardThunk = () => scope.Symbols.TryGetValue(local, out var s) ? s : ReferenceEquals(scope, ModuleScope) ? null : scope.LookupAny(local);
            }

            ExportMap[exported] = fwd;
        }
    }

    private void CheckExportNamed(ExportNamedDeclaration en)
    {
        if (en.Source is { } src)
        {
            var m = Session.LoadFrom(Path, src);
            if (m is null)
            {
                Err("TS2307", $"Cannot find module '{src}' or its corresponding type declarations.", en);
                return;
            }

            foreach (var spec in en.Specifiers)
            {
                string local = spec.Local is Identifier li ? li.Name : ((LiteralExpression)spec.Local).Value;
                if (m.ResolveExport(local) is null)
                {
                    Err("TS2305", $"Module '\"{src}\"' has no exported member '{local}'.", spec);
                }
            }

            return;
        }

        foreach (var spec in en.Specifiers)
        {
            string local = spec.Local is Identifier li ? li.Name : ((LiteralExpression)spec.Local).Value;
            if (CurrentScope.LookupAny(local) is null)
            {
                Err("TS2304", $"Cannot find name '{local}'.", spec.Local);
            }
        }
    }

    public Sym? ResolveExport(string name) => ResolveExport(name, null);

    // `seen` breaks `export * from` cycles (a.ts re-exports b.ts which re-exports a.ts): each module is searched once per lookup.
    private Sym? ResolveExport(string name, HashSet<ModuleChecker>? seen)
    {
        DeepSource.Check();
        if (IsUntyped)
        {
            if (!_untyped.TryGetValue(name, out var any))
            {
                _untyped[name] = any = new Sym(name, SymKind.Import, this) { HasValue = true, ValueThunk = () => Store.Any };
            }

            return any;
        }

        if (AllowsAnyExport && !ExportMap.ContainsKey(name))
        {
            var any = new Sym(name, SymKind.Variable, this) { HasValue = true, HasType = true };
            any.SetValueType(Store.Any);
            any.SetDeclaredType(Store.Any);
            ExportMap[name] = any;
        }

        if (name != ExportEquals && ExportMap.ContainsKey(ExportEquals) && !ExportMap.ContainsKey(name))
        {
            return ExportOfAssignment(name);
        }

        if (ExportMap.TryGetValue(name, out var s))
        {
            var r = s.Resolved();
            return ReferenceEquals(r, s) && s.ForwardThunk is not null ? null : r;
        }

        if (name == "default")
        {
            return null;
        }

        if (_starExports.Count == 0)
        {
            return null;
        }

        seen ??= [];
        if (!seen.Add(this))
        {
            return null;
        }

        foreach (var star in _starExports)
        {
            var m = star();
            if (m is not null && !ReferenceEquals(m, this) && m.ResolveExport(name, seen) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    public IEnumerable<string> ExportNames() => ExportNames(null);

    private HashSet<string> ExportNames(HashSet<ModuleChecker>? seen)
    {
        DeepSource.Check();
        var names = new HashSet<string>(ExportMap.Keys);
        seen ??= [];
        if (!seen.Add(this))
        {
            return names;
        }

        foreach (var star in _starExports)
        {
            if (star() is { } m && !ReferenceEquals(m, this))
            {
                foreach (var n in m.ExportNames(seen).Where(n => n != "default"))
                {
                    names.Add(n);
                }
            }
        }

        return names;
    }

    internal TypeSymbol ModuleNamespaceType(ModuleChecker? m)
    {
        if (m is null)
        {
            return Store.Error;
        }

        if (m.IsUntyped)
        {
            return Store.Any;
        }

        if (m.ExportMap.ContainsKey(ExportEquals))
        {
            return m.ResolveExport(ExportEquals)?.GetValueType() ?? Store.Error;
        }

        var members = new List<MemberSymbol>();
        foreach (var name in m.ExportNames())
        {
            var sym = m.ResolveExport(name);
            if (sym is null || !sym.HasValueFacet)
            {
                continue;
            }

            var s = sym;
            members.Add(new MemberSymbol(Session.Universe, name, () => s.GetValueType() ?? Store.Error) { IsReadonly = true, Kind = MemberKind.Property, Doc = s.Doc, Span = s.Span });
        }

        return Store.NewObject(members, [], [], null, null, []);
    }
}
