using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

internal sealed partial class TreeAnalyzer
{
    // ---- binding patterns ------------------------------------------------------------------

    private void DeclareBinding(Identifier id, BindingKind kind)
    {
        switch (kind)
        {
            case BindingKind.Var:
                ScopeRules.DeclareVar(_scope, id.Name, id.Span, false, this);
                break;
            case BindingKind.Parameter:
                ScopeRules.DeclareParameter(_scope, id.Name, id.Span);
                break;
            default:
                ScopeRules.DeclareLexical(_scope, id.Name, kind, id.Span, this);
                break;
        }
    }

    /// <summary>A BindingIdentifier or binding pattern: its names are checked and declared as <paramref name="kind"/> says (ECMA-262 13.1.1, 14.3.1.1, 14.3.2).</summary>
    private Node VisitBindingTarget(Node n, BindingKind kind)
    {
        Enter(n);
        try
        {
            switch (n)
            {
                case Identifier id:
                    VisitBindingName(id, kind);
                    return id;
                case ArrayPattern ap:
                    return VisitArrayBindingPattern(ap, kind);
                case ObjectPattern op:
                    return VisitObjectBindingPattern(op, kind);
                default:
                    Invalid(n, "a " + n.Kind + " cannot be bound");
                    return n;
            }
        }
        finally
        {
            Leave();
        }
    }

    private void VisitBindingName(Identifier id, BindingKind kind)
    {
        CheckBindingIdentifier(id);
        if (id.Name == "let" && kind is BindingKind.Let or BindingKind.Const or BindingKind.Class)
        {
            Report("let-binding", Messages.LetLexicallyBound, id.Start, id.End);
        }

        if (_coverParams && id.Name == "arguments")
        {
            if (_fn.InClassFieldInit)
            {
                Report("arguments-in-field", Messages.ArgumentsInClassField, id.Start, id.End);
            }

            _fn.MarkUsesArguments();
        }

        DeclareBinding(id, kind);
    }

    private Node VisitBindingElement(Node n, BindingKind kind)
    {
        if (n is AssignmentPattern ap)
        {
            Node left = VisitBindingTarget(ap.Left, kind);
            Expression right = VisitExpr(ap.Right);
            return Finish(ap, left, right);
        }

        return VisitBindingTarget(n, kind);
    }

    /// <summary>The comma after a rest element, where the parser reports that the rest element is not last.</summary>
    private void ReportRestNotLast(Node rest, int limit)
    {
        int comma = FindToken(rest.End, limit, ",");
        Report("rest-not-last", Messages.RestNotLastElement, comma < 0 ? rest.Start : comma, comma < 0 ? rest.End : comma + 1);
    }

    private Node VisitArrayBindingPattern(ArrayPattern ap, BindingKind kind)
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
                    ReportRestNotLast(r, ap.End);
                }

                Node arg = r.Argument;
                if (arg is AssignmentPattern rap)
                {
                    Report("invalid-destructuring-target", Messages.InvalidDestructuringTarget, rap.Start, rap.End);
                    Node l = VisitBindingTarget(rap.Left, kind);
                    VisitExpr(rap.Right);
                    kids.Add(Finish(r, l));
                }
                else
                {
                    kids.Add(Finish(r, VisitBindingTarget(arg, kind)));
                }
            }
            else
            {
                kids.Add(VisitBindingElement(el, kind));
            }
        }

        return FinishList(ap, kids);
    }

    private Node VisitObjectBindingPattern(ObjectPattern op, BindingKind kind)
    {
        var kids = new List<Node?>(op.Properties.Count);
        for (int i = 0; i < op.Properties.Count; i++)
        {
            Node p = op.Properties[i];
            if (p is RestElement r)
            {
                if (i != op.Properties.Count - 1)
                {
                    ReportRestNotLast(r, op.End);
                }

                if (r.Argument is Identifier rid)
                {
                    VisitBindingName(rid, kind);
                    kids.Add(r);
                }
                else
                {
                    Report("unexpected-token", "Unexpected token '" + SnippetAt(r.Argument.Start, 1) + "'", r.Argument.Start, r.Argument.Start + 1);
                    kids.Add(r);
                }
            }
            else if (p is Property prop && prop.PropertyKind == PropertyKind.Init)
            {
                Node key = prop.Computed ? VisitExpr((Expression)prop.Key) : prop.Key;
                Node value;
                if (prop.Shorthand)
                {
                    Identifier? id = prop.Value as Identifier ?? (prop.Value as AssignmentPattern)?.Left as Identifier;
                    if (id is null)
                    {
                        Invalid(prop.Value, "the value of a shorthand binding property is its name");
                        value = prop.Value;
                    }
                    else
                    {
                        VisitBindingName(id, kind);
                        if (prop.Value is AssignmentPattern sap)
                        {
                            Expression def = VisitExpr(sap.Right);
                            value = Finish(sap, id, def);
                        }
                        else
                        {
                            value = id;
                        }
                    }
                }
                else
                {
                    value = VisitBindingElement(prop.Value, kind);
                }

                kids.Add(Finish(prop, key, value));
            }
            else
            {
                Invalid(p, "an object binding pattern holds properties and a rest element, not a " + p.Kind);
                kids.Add(p);
            }
        }

        return FinishList(op, kids);
    }

    private string SnippetAt(int pos, int length) => pos >= 0 && pos + length <= _s.Length ? _s.Substring(pos, length) : "";

    // ---- functions -------------------------------------------------------------------------

    private FunctionNode VisitFunctionExpression(FunctionNode f)
    {
        if (f.IsArrow)
        {
            return VisitArrow(f);
        }

        if (f.Id is { } id)
        {
            CheckFunctionExpressionName(id, f.IsGenerator, f.IsAsync);
        }

        return VisitFunctionCore(f, FunctionFlavor.Normal);
    }

    // 15.2.1: the name of a function expression is bound inside the function, so the function's own
    // generator/async kind (not the enclosing code's) decides whether yield/await may be the name.
    private void CheckFunctionExpressionName(Identifier id, bool isGen, bool isAsync)
    {
        string name = id.Name;
        if (CheckReservedWord(id))
        {
            return;
        }

        if (name == "yield" && (_strict || isGen))
        {
            Report(_strict ? "strict-reserved-word" : "reserved-word", _strict ? Messages.UnexpectedStrictReserved : "Unexpected identifier 'yield'", id.Start, id.End);
        }
        else if (name == "await" && (_module || isAsync))
        {
            Report("reserved-word", Messages.UnexpectedReserved, id.Start, id.End);
        }
        else if (_strict && name is "implements" or "interface" or "let" or "package" or "private" or "protected" or "public" or "static")
        {
            Report("strict-reserved-word", Messages.UnexpectedStrictReserved, id.Start, id.End);
        }
        else if (_strict && name is "eval" or "arguments")
        {
            Report("strict-eval-arguments", Messages.UnexpectedEvalOrArguments, id.Start, id.End);
        }
    }

    private int RightParenBefore(Node body, int fallback)
    {
        int at = Math.Min(body.Start - 1, _s.Length - 1);
        while (at >= 0 && _s[at] != ')')
        {
            at--;
        }

        return at < 0 ? fallback : at + 1;
    }

    /// <summary>
    /// ECMA-262 15.2 - 15.8 for a non-arrow function: its parameters are read in its own scope with the strictness of the code around it, its body decides
    /// its own strictness, and the rules that depend on the final strictness run last.
    /// </summary>
    private FunctionNode VisitFunctionCore(FunctionNode f, FunctionFlavor flavor)
    {
        Enter(f);
        FnState outer = _fn;
        bool savedStrict = _strict;
        bool savedFromDirective = _strictFromDirective;
        bool savedUseStrictFound = _useStrictFound;
        int savedUseStrictStart = _useStrictStart;
        _strictFromDirective = false;
        _useStrictFound = false;
        var fn = new FnState
        {
            Parent = outer,
            IsAsync = f.IsAsync,
            IsGenerator = f.IsGenerator,
            CanReturn = true,
            AllowNewTarget = true,
            AllowSuperProperty = flavor is not FunctionFlavor.Normal,
            AllowSuperCall = flavor == FunctionFlavor.DerivedConstructor,
        };
        _fn = fn;
        bool savedCover = _coverParams;
        _coverParams = false;
        Scope scope = PushScope(ScopeKind.Function, f.Start);
        try
        {
            fn.InParameters = true;
            List<Node> newParams = VisitParameters(f.Params, out bool simple);
            fn.InParameters = false;
            scope.HasParameterExpressions = !simple;
            if (f.IsGenerator && fn.YieldPos >= 0)
            {
                Report("yield-in-parameter", Messages.YieldInParameter, fn.YieldPos, fn.YieldPos + 5);
            }

            if (f.IsAsync && fn.AwaitPos >= 0)
            {
                Report("await-in-parameter", Messages.AwaitInParameter, fn.AwaitPos, fn.AwaitPos + 5);
            }

            if (flavor == FunctionFlavor.Getter && f.Params.Count != 0)
            {
                Report("getter-params", Messages.GetterParams, f.Params[0].Start, f.Params[^1].End);
            }
            else if (flavor == FunctionFlavor.Setter)
            {
                if (f.Params.Count != 1)
                {
                    int rp = RightParenBefore(f.Body, f.Params.Count > 0 ? f.Params[^1].End : f.Start);
                    Report("setter-params", Messages.SetterParams, f.Params.Count > 0 ? f.Params[0].Start : rp - 1, rp);
                }
                else if (f.Params[0] is RestElement)
                {
                    Report("setter-rest", Messages.SetterRest, f.Params[0].Start, f.Params[0].End);
                }
            }

            var block = (BlockStatement)f.Body;
            List<Node> body = VisitBody(block.Body);
            bool viaDirective = _strictFromDirective;
            bool useStrict = _useStrictFound;
            bool strictNow = _strict;
            var bound = new List<Identifier>();
            foreach (Node p in f.Params)
            {
                ParameterRules.CollectBound(p, bound);
            }

            bool allowDup = !strictNow && simple && flavor == FunctionFlavor.Normal;
            ParameterRules.Check(f.Params.Count > 0 ? f.Params[0].Start : 0, bound, simple, allowDup, viaDirective, useStrict, strictNow, f.Id, _useStrictStart, this);
            scope.IsStrict = strictNow;
            return new FunctionNode(f.Start, f.End, f.Id, newParams, new BlockStatement(block.Start, block.End, body, null), f.IsAsync, f.IsGenerator, false, flavor, strictNow, simple, scope, fn.UsesArguments, fn.UsesThis, fn.HasDirectEval)
            {
                IsParenthesized = f.IsParenthesized,
                HostData = f.HostData,
            };
        }
        finally
        {
            _strict = savedStrict;
            _strictFromDirective = savedFromDirective;
            _useStrictFound = savedUseStrictFound;
            _useStrictStart = savedUseStrictStart;
            _coverParams = savedCover;
            PopScope();
            _fn = outer;
            Leave();
        }
    }

    /// <summary>Visits a formal parameter list in the current scope (ECMA-262 15.1.1; a rest parameter is last and has no initializer).</summary>
    private List<Node> VisitParameters(IReadOnlyList<Node> parameters, out bool simple)
    {
        simple = true;
        var result = new List<Node>(parameters.Count);
        for (int i = 0; i < parameters.Count; i++)
        {
            Node p = parameters[i];
            if (p is RestElement r)
            {
                simple = false;
                Node arg = r.Argument;
                Node target;
                if (arg is AssignmentPattern rap)
                {
                    Report("rest-initializer", Messages.RestParameterInit, rap.Start, rap.End);
                    Node l = VisitBindingTarget(rap.Left, BindingKind.Parameter);
                    VisitExpr(rap.Right);
                    target = l;
                }
                else
                {
                    target = VisitBindingTarget(arg, BindingKind.Parameter);
                }

                if (i != parameters.Count - 1)
                {
                    Report("rest-not-last", Messages.RestNotLastParameter, r.Start, r.End);
                }

                result.Add(ReferenceEquals(target, arg) ? r : Finish(r, target));
                continue;
            }

            if (p is not Identifier)
            {
                simple = false;
            }

            result.Add(VisitBindingElement(p, BindingKind.Parameter));
        }

        return result;
    }

    /// <summary>
    /// ECMA-262 15.3.1 and 15.9.1: an arrow function's parameters are an expression-level cover grammar, so they are read with the function around the arrow
    /// (its strictness, its yield and await), and what they used belongs to the arrow too.
    /// </summary>
    private FunctionNode VisitArrow(FunctionNode f)
    {
        Enter(f);
        FnState outerFn = _fn;

        // BeginCover: the parameters are visited with fresh use flags so that what they used can be told apart.
        bool snapThis = outerFn.UsesThis;
        bool snapArgs = outerFn.UsesArguments;
        bool snapEval = outerFn.HasDirectEval;
        int snapYield = outerFn.YieldPos;
        int snapAwait = outerFn.AwaitPos;
        int snapAwaitIdent = outerFn.AwaitIdentPos;
        outerFn.UsesThis = false;
        outerFn.UsesArguments = false;
        outerFn.HasDirectEval = false;
        outerFn.YieldPos = -1;
        outerFn.AwaitPos = -1;
        outerFn.AwaitIdentPos = -1;

        bool savedStrict = _strict;
        bool savedStrictFromDirective = _strictFromDirective;
        bool savedUseStrictFound = _useStrictFound;
        int savedUseStrictStart = _useStrictStart;
        Scope scope = PushScope(ScopeKind.Function, f.Start);
        scope.IsArrowFunction = true;
        bool savedCover = _coverParams;
        try
        {
            // `x => ...` and `async x => ...` are read as a binding name; `(x) => ...` is first read as an expression (ECMA-262 15.3, CoverParenthesizedExpressionAndArrowParameterList).
            bool bare = f.Params.Count == 1 && f.Params[0] is Identifier pid && FindToken(f.Start, pid.Start, "(") < 0;
            _coverParams = !bare;
            List<Node> newParams = VisitParameters(f.Params, out bool simple);
            _coverParams = false;

            if (outerFn.YieldPos >= 0)
            {
                Report("yield-in-parameter", Messages.YieldInParameter, outerFn.YieldPos, outerFn.YieldPos + 5);
            }

            if (outerFn.AwaitPos >= 0)
            {
                Report("await-in-parameter", Messages.AwaitInParameter, outerFn.AwaitPos, outerFn.AwaitPos + 5);
            }

            if (f.IsAsync && outerFn.AwaitIdentPos >= 0)
            {
                Report("reserved-word", Messages.UnexpectedReserved, outerFn.AwaitIdentPos, outerFn.AwaitIdentPos + 5);
            }

            // Flags found while reading the parameters belong to the arrow (and still to the enclosing function).
            bool coverThis = outerFn.UsesThis;
            bool coverArgs = outerFn.UsesArguments;
            bool coverEval = outerFn.HasDirectEval;
            outerFn.UsesThis |= snapThis;
            outerFn.UsesArguments |= snapArgs;
            outerFn.HasDirectEval |= snapEval;
            outerFn.YieldPos = snapYield;
            outerFn.AwaitPos = snapAwait;
            if (snapAwaitIdent >= 0)
            {
                outerFn.AwaitIdentPos = snapAwaitIdent;
            }

            var fn = new FnState
            {
                Parent = outerFn,
                IsAsync = f.IsAsync,
                IsArrow = true,
                CanReturn = true,
                AllowSuperProperty = outerFn.AllowSuperProperty,
                AllowSuperCall = outerFn.AllowSuperCall,
                AllowNewTarget = outerFn.AllowNewTarget,
                InClassFieldInit = outerFn.InClassFieldInit,
                UsesThis = coverThis,
                UsesArguments = coverArgs,
                HasDirectEval = coverEval,
            };
            if (snapEval || coverEval)
            {
                scope.ContainsDirectEval = true;
            }

            scope.HasParameterExpressions = !simple;
            _fn = fn;
            _strictFromDirective = false;
            _useStrictFound = false;
            Node body;
            if (f.Body is BlockStatement block)
            {
                body = new BlockStatement(block.Start, block.End, VisitBody(block.Body), null);
            }
            else
            {
                body = VisitExpr((Expression)f.Body);
            }

            bool viaDirective = _strictFromDirective;
            bool useStrict = _useStrictFound;
            bool strictNow = _strict;
            var bound = new List<Identifier>();
            foreach (Node p in f.Params)
            {
                ParameterRules.CollectBound(p, bound);
            }

            ParameterRules.Check(f.Params.Count > 0 ? f.Params[0].Start : 0, bound, simple, false, viaDirective, useStrict, strictNow, null, _useStrictStart, this);
            scope.IsStrict = strictNow;
            outerFn.UsesThis |= fn.UsesThis;
            outerFn.UsesArguments |= fn.UsesArguments;
            outerFn.HasDirectEval |= fn.HasDirectEval;
            return new FunctionNode(f.Start, f.End, null, newParams, body, f.IsAsync, false, true, FunctionFlavor.Arrow, strictNow, simple, scope, fn.UsesArguments, fn.UsesThis, fn.HasDirectEval)
            {
                IsParenthesized = f.IsParenthesized,
                HostData = f.HostData,
            };
        }
        finally
        {
            _strict = savedStrict;
            _strictFromDirective = savedStrictFromDirective;
            _useStrictFound = savedUseStrictFound;
            _useStrictStart = savedUseStrictStart;
            _coverParams = savedCover;
            PopScope();
            _fn = outerFn;
            Leave();
        }
    }

    // ---- classes ---------------------------------------------------------------------------

    private static string? StaticKeyName(Node key, bool computed)
    {
        if (computed)
        {
            return null;
        }

        return key switch { Identifier i => i.Name, StringLiteral s => s.Value, _ => null };
    }

    private Node VisitClassKey(Node key, bool computed) => computed ? VisitExpr((Expression)key) : key;

    /// <summary>ECMA-262 15.7: a class body is strict code; its element rules and private names are checked as the parser checks them.</summary>
    private ClassNode VisitClass(ClassNode c, bool declaration, bool allowAnonymous = false)
    {
        Enter(c);
        bool savedStrict = _strict;
        _strict = true;
        try
        {
            Identifier? id = c.Id;
            if (id is not null)
            {
                CheckBindingIdentifier(id);
                if (id.Name == "let")
                {
                    Report("let-binding", Messages.LetLexicallyBound, id.Start, id.End);
                }

                if (declaration)
                {
                    ScopeRules.DeclareLexical(_scope, id.Name, BindingKind.Class, id.Span, this);
                }
            }
            else if (declaration && !allowAnonymous)
            {
                int brace = FindToken(c.Start + 5, c.End, "{");
                Report("unexpected-token", UnexpectedTokenMessage("{"), brace < 0 ? c.Start : brace, brace < 0 ? c.End : brace + 1);
            }

            Scope scope = PushScope(ScopeKind.Class, c.Start);
            scope.IsStrict = true;
            try
            {
                if (id is not null)
                {
                    scope.Add(id.Name, BindingKind.Class, id.Span);
                }

                Expression? superClass = c.SuperClass is null ? null : VisitExpr(c.SuperClass);
                var ctx = new ClassCtx();
                _classes.Add(ctx);
                scope._privateNames = ctx.Declared;
                bool seenConstructor = false;
                var members = new List<Node>(c.Members.Count);
                foreach (Node m in c.Members)
                {
                    members.Add(m switch
                    {
                        MethodDefinition md => VisitMethodDefinition(md, ctx, c.SuperClass is not null, ref seenConstructor),
                        PropertyDefinition pd => VisitFieldDefinition(pd, ctx),
                        StaticBlock sb => VisitStaticBlock(sb),
                        _ => InvalidMember(m),
                    });
                }

                ClassCtx.EndClass(_classes, ctx, this);
                return new ClassNode(c.Start, c.End, id, superClass, members, scope)
                {
                    IsParenthesized = c.IsParenthesized,
                    HostData = c.HostData,
                };
            }
            finally
            {
                PopScope();
            }
        }
        finally
        {
            _strict = savedStrict;
            Leave();
        }
    }

    private Node InvalidMember(Node m)
    {
        Invalid(m, "a class body holds methods, fields and static blocks, not a " + m.Kind);
        return m;
    }

    private MethodDefinition VisitMethodDefinition(MethodDefinition md, ClassCtx ctx, bool hasHeritage, ref bool seenConstructor)
    {
        Enter(md);
        try
        {
            Node key = VisitClassKey(md.Key, md.Computed);
            string? name = StaticKeyName(md.Key, md.Computed);
            bool isAsync = md.Value.IsAsync;
            bool isGen = md.Value.IsGenerator;
            ClassMemberKind kind = md.MemberKind is ClassMemberKind.Constructor ? ClassMemberKind.Method : md.MemberKind;
            FunctionFlavor flavor = kind switch
            {
                ClassMemberKind.Get => FunctionFlavor.Getter,
                ClassMemberKind.Set => FunctionFlavor.Setter,
                _ => FunctionFlavor.Method,
            };
            bool isCtor = !md.IsStatic && md.Key is not PrivateIdentifier && name == "constructor";
            if (md.MemberKind == ClassMemberKind.Constructor && !isCtor)
            {
                Invalid(md, "a constructor is the non-static method named constructor");
            }

            if (isCtor)
            {
                if (kind != ClassMemberKind.Method)
                {
                    Report("constructor-accessor", Messages.ConstructorAccessor, md.Key.Start, md.Key.End);
                }
                else if (isGen || isAsync)
                {
                    Report("constructor-special", Messages.Format(Messages.ConstructorSpecial, isGen ? " generator" : "n async method"), md.Key.Start, md.Key.End);
                }
                else
                {
                    if (seenConstructor)
                    {
                        Report("duplicate-constructor", Messages.DuplicateConstructor, md.Key.Start, md.Key.End);
                    }

                    seenConstructor = true;
                    kind = ClassMemberKind.Constructor;
                    flavor = hasHeritage ? FunctionFlavor.DerivedConstructor : FunctionFlavor.BaseConstructor;
                }
            }

            if (md.IsStatic && name == "prototype")
            {
                Report("static-prototype", Messages.StaticPrototype, md.Key.Start, md.Key.End);
            }

            if (md.Key is PrivateIdentifier pk)
            {
                PrivateKind pkind = (kind, md.IsStatic) switch
                {
                    (ClassMemberKind.Get, false) => PrivateKind.Getter,
                    (ClassMemberKind.Set, false) => PrivateKind.Setter,
                    (ClassMemberKind.Get, true) => PrivateKind.StaticGetter,
                    (ClassMemberKind.Set, true) => PrivateKind.StaticSetter,
                    (_, false) => PrivateKind.Method,
                    _ => PrivateKind.StaticMethod,
                };
                ctx.Declare(pk.Name, pkind, pk.Span, this);
            }

            FunctionNode f = VisitFunctionCore(md.Value, flavor);
            return new MethodDefinition(md.Start, md.End, kind, key, md.Computed, md.IsStatic, f);
        }
        finally
        {
            Leave();
        }
    }

    private PropertyDefinition VisitFieldDefinition(PropertyDefinition pd, ClassCtx ctx)
    {
        Enter(pd);
        try
        {
            Node key = VisitClassKey(pd.Key, pd.Computed);
            string? name = StaticKeyName(pd.Key, pd.Computed);
            if (name == "constructor" && pd.Key is not PrivateIdentifier)
            {
                Report("field-constructor", Messages.FieldConstructor, pd.Key.Start, pd.Key.End);
            }
            else if (pd.IsStatic && name == "prototype")
            {
                Report("static-prototype", Messages.StaticPrototype, pd.Key.Start, pd.Key.End);
            }

            if (pd.Key is PrivateIdentifier fk)
            {
                ctx.Declare(fk.Name, pd.IsStatic ? PrivateKind.StaticField : PrivateKind.Field, fk.Span, this);
            }

            Expression? init = null;
            Scope? initScope = null;
            if (pd.Value is not null)
            {
                FnState outer = _fn;
                _fn = new FnState
                {
                    Parent = outer,
                    CanReturn = false,
                    AllowNewTarget = true,
                    AllowSuperProperty = true,
                    InClassFieldInit = true,
                };
                initScope = PushScope(ScopeKind.ClassFieldInitializer, pd.Value.Start);
                try
                {
                    init = VisitExpr(pd.Value);
                }
                finally
                {
                    PopScope();
                    _fn = outer;
                }
            }

            return new PropertyDefinition(pd.Start, pd.End, key, pd.Computed, pd.IsStatic, init, initScope) { HostData = pd.HostData };
        }
        finally
        {
            Leave();
        }
    }

    private StaticBlock VisitStaticBlock(StaticBlock sb)
    {
        Enter(sb);
        FnState outer = _fn;
        _fn = new FnState
        {
            Parent = outer,
            CanReturn = false,
            AllowNewTarget = true,
            AllowSuperProperty = true,
            InClassFieldInit = true,
            InStaticBlock = true,
        };
        Scope scope = PushScope(ScopeKind.ClassStaticBlock, sb.Start);
        try
        {
            var body = new List<Node>(sb.Body.Count);
            foreach (Node st in sb.Body)
            {
                body.Add(VisitStmt(st, StmtCtx.List));
            }

            return new StaticBlock(sb.Start, sb.End, body, scope);
        }
        finally
        {
            PopScope();
            _fn = outer;
            Leave();
        }
    }
}
