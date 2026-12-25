using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    private readonly Dictionary<Node, FnInfo> _fnInfos = [];

    // ---------- functions ----------

    /// <summary>Builds the signature (and scope) for a function-like node; the same node always yields the same info.</summary>
    private FnInfo GetFn(Node node, IReadOnlyList<TypeParameter> tps, IReadOnlyList<Parameter> ps, TypeNode? ret, bool isAsync, bool isGenerator, DocInfo doc, bool isMethod, SignatureSymbol? contextual = null, bool cache = true)
    {
        if (cache && _fnInfos.TryGetValue(node, out var existing))
        {
            return existing;
        }

        var scope = NewScope(isFunction: true);
        FnInfo? info = null;
        info = Run(_ctx with { Scope = scope }, () =>
        {
            var sig = new SignatureSymbol { Span = node.Span, Doc = doc, IsMethod = isMethod, IsAsync = isAsync };
            sig.TypeParameters = DeclareTypeParams(tps, scope);
            MarkNoInfer(sig.TypeParameters, ps);
            sig.Parameters = BuildParameterSymbols(ps, sig, contextual);
            foreach (var prm in sig.Parameters)
            {
                if (doc.Tags.FirstOrDefault(t => t.Name == "param" && t.ParamName == prm.Name) is { } pt)
                {
                    prm.Description = pt.Text;
                }
            }

            var i = new FnInfo { Node = node, Sig = sig, Scope = scope, Ctx = _ctx, ReturnAnnotated = ret is not null };
            if (ret is not null)
            {
                ApplyReturn(sig, ret, ps);
                if (sig.ReturnType.Kind != TypeKind.Any || ret is KeywordType)
                {
                    // keep annotation as written
                }
            }
            else
            {
                sig.CircularFallback = Store.Error;
                sig.Defer(Session.Universe, () => InferReturnType(i));
            }

            return i;
        });
        if (cache)
        {
            _fnInfos[node] = info;
        }

        return info;
    }

    // `NoInfer<T>` reads as `T`, so what it still has to stop is noted on the parameter: no union is made of arguments that disagree
    private static void MarkNoInfer(IReadOnlyList<TypeSymbol> typeParameters, IReadOnlyList<Parameter> parameters)
    {
        if (typeParameters.Count == 0)
        {
            return;
        }

        var pending = new Stack<Node>();
        foreach (var p in parameters)
        {
            if (p.Type is not null)
            {
                pending.Push(p.Type);
            }
        }

        while (pending.TryPop(out var node))
        {
            if (node is TypeReferenceType { Name: Identifier { Name: "NoInfer" } })
            {
                foreach (var t in typeParameters)
                {
                    t.HasNoInfer = true;
                }

                return;
            }

            SyntaxWalk.ForEachChild(node, pending.Push);
        }
    }

    private FnInfo BuildSigFromNodes(IReadOnlyList<TypeParameter> tps, IReadOnlyList<Parameter> ps, TypeNode? ret, Node node, bool isAsync, DocInfo doc, bool isMethod)
    {
        // signatures without bodies (types, overloads): an absent return annotation means `any` in TS; here it is an error unless ambient
        var info = GetFn(node, tps, ps, ret ?? new KeywordType { Keyword = "any", Span = node.Span }, isAsync, false, doc, isMethod);
        if (ret is null && !IsLib)
        {
            Err("TS7010", "Signature lacks a return type annotation, which implicitly has an 'any' return type.", node);
        }

        return info;
    }

    private Func<TypeSymbol> FunctionValueThunk(List<FunctionDeclaration> group, Sym sym)
    {
        var ctx = _ctx;
        return () => Run(ctx with { Flow = Flow.Empty() }, () =>
        {
            var infos = group.Select(fd => FunctionInfoOf(fd)).ToList();
            var overloads = infos.Where(i => ((FunctionDeclaration)i.Node).Body is null).ToList();
            var chosen = overloads.Count > 0 ? overloads : infos;
            var scopeTps = ctx.Scope.TypeParamsInScope;
            var t = Store.NewObject(ExpandoMembers(sym.Name, ctx), chosen.Select(i => i.Sig).ToList(), [], null, null, scopeTps);
            t.Doc = sym.Doc;
            return t;
        });
    }

    private FnInfo FunctionInfoOf(FunctionDeclaration fd) =>
        GetFn(fd, fd.TypeParameters, fd.Parameters, fd.ReturnType, fd.IsAsync, fd.IsGenerator, DocOf(fd), isMethod: false);

    private FnInfo ArrowInfo(ArrowFunction af, SignatureSymbol? contextual, bool cache)
    {
        var doc = DocInfo.Empty;
        return GetFn(af, af.TypeParameters, af.Parameters, af.ReturnType, af.IsAsync, false, doc, false, contextual, cache);
    }

    // ---------- bodies ----------

    /// <summary>Checks a function body once and returns the inferred return type (declared return types are checked per return).</summary>
    private TypeSymbol CheckFunctionBody(FnInfo info, Ctx? outer = null, TypeSymbol? thisType = null, TypeSymbol? contextualReturn = null, bool isCtor = false)
    {
        if (info.Checked)
        {
            return info.Inferred ?? info.Sig.ReturnType;
        }

        if (info.Resolving)
        {
            return Store.Error;
        }

        info.Resolving = true;
        try
        {
            var (paramList, bodyNode, isAsync, isGen, isArrow) = FnParts(info.Node);
            var fn = new FnCtx
            {
                Parent = info.Ctx.Fn,
                DeclaredReturn = info.ReturnAnnotated ? DeclaredReturnFor(info) : null,
                // an async function's returns are matched against what the expected promise holds
                ContextualReturn = isAsync && contextualReturn is { IsGeneric: false } ? Store.Awaited(contextualReturn) : contextualReturn,
                IsAsync = isAsync,
                IsGenerator = isGen,
                IsArrow = isArrow,
                IsConstructor = isCtor,
            };
            var baseCtx = outer ?? info.Ctx;
            var flow = (outer ?? info.Ctx).Flow.ForClosure();
            KeepNarrowings(outer ?? info.Ctx, flow, info.Node);
            var ctx = baseCtx with
            {
                Scope = info.Scope,
                Flow = flow,
                Fn = fn,
                This = isArrow ? baseCtx.This : (thisType ?? info.ThisOverride ?? info.Sig.ThisType ?? baseCtx.This),
            };
            TypeSymbol result = Store.Void;
            Run(ctx, () =>
            {
                BindParamSyms(info, paramList);
                if (bodyNode is Block block)
                {
                    HoistVars(block.Statements, info.Scope);
                    BindStatements(block.Statements, info.Scope, topLevel: false);
                    CheckStatements(block.Statements);
                    bool endReachable = !_ctx.Flow.Unreachable;
                    result = FinishReturn(info, fn, endReachable, block);
                    if (block.Statements is [ReturnStatement { Argument: { } only }] && !isAsync && !isGen && !isCtor)
                    {
                        _ctx = _ctx with { Flow = flow };
                        InferPredicate(info, paramList, only, result);
                    }
                }
                else if (bodyNode is Expression expr)
                {
                    var declared = fn.DeclaredReturn;
                    fn.InReturn = declared is null;
                    var exprType = CheckExpr(expr, isAsync && declared is not null ? Store.AwaitedElement(declared) ?? declared : (declared ?? fn.ContextualReturn));
                    if (declared is not null)
                    {
                        var expected = isAsync ? (Store.AwaitedElement(declared) ?? declared) : declared;
                        var actual = isAsync ? Store.Awaited(exprType) : exprType;
                        if (!(expected.Kind == TypeKind.Void))
                        {
                            CheckAssignable(actual, expected, expr);
                        }

                        result = declared;
                    }
                    else
                    {
                        var widened = PreserveLiteralReturn(fn.ContextualReturn) ? exprType : Store.Widen(exprType);
                        result = isAsync ? Store.PromiseOf(Store.Awaited(widened)) : widened;
                        if (!isAsync)
                        {
                            InferPredicate(info, paramList, expr, result);
                        }
                    }
                }

                return 0;
            });
            // A function expression's result belongs to the context it was checked in, speculative or not: without it, asking for its return type would check the
            // body again with no context at all.
            if (!Speculating || info.Node is ArrowFunction or FunctionExpression)
            {
                info.Inferred = result;
                info.Checked = !Speculating;
            }

            return result;
        }
        finally
        {
            info.Resolving = false;
        }
    }

    private TypeSymbol DeclaredReturnFor(FnInfo info)
    {
        var rt = info.Sig.ReturnType;
        if (_ctx.This is { } self && self.Declaration.ThisParameter is { } tp)
        {
            return Store.Substitute(rt, new TypeMapper([tp], [self]));
        }

        return rt;
    }

    private static bool PreserveLiteralReturn(TypeSymbol? contextualReturn) =>
        contextualReturn is not null && (AsksForLiteral(contextualReturn) || (contextualReturn.Kind == TypeKind.Union && contextualReturn.Types.Any(AsksForLiteral)) || contextualReturn.Kind == TypeKind.TypeParameter);

    private static bool AsksForLiteral(TypeSymbol t) => t.IsLiteral || t.Kind == TypeKind.TemplateLiteral;

    private static (IReadOnlyList<Parameter> Params, Node? Body, bool IsAsync, bool IsGenerator, bool IsArrow) FnParts(Node n) => n switch
    {
        FunctionDeclaration f => (f.Parameters, f.Body, f.IsAsync, f.IsGenerator, false),
        FunctionExpression f => (f.Parameters, f.Body, f.IsAsync, f.IsGenerator, false),
        ArrowFunction a => (a.Parameters, a.Body, a.IsAsync, false, true),
        MethodDeclaration m => (m.Parameters, m.Body, m.IsAsync, m.IsGenerator, false),
        AccessorDeclaration a => (a.Parameters, a.Body, false, false, false),
        ConstructorDeclaration c => (c.Parameters, c.Body, false, false, false),
        _ => ([], null, false, false, false),
    };

    private void BindParamSyms(FnInfo info, IReadOnlyList<Parameter> paramNodes)
    {
        if (info.Node is not ArrowFunction)
        {
            var arguments = new Sym("arguments", SymKind.Variable, this) { HasValue = true, IsConst = true };
            arguments.SetValueType(Store.Any);
            info.Scope.Symbols.TryAdd(arguments.Name, arguments);
        }

        int pi = 0;
        foreach (var p in paramNodes)
        {
            if (p.Name is Identifier { Name: "this" })
            {
                continue;
            }

            var sigParam = info.Sig.Parameters[pi++];
            var ptype = sigParam.Type;
            TypeSymbol bodyType = sigParam.IsOptional && p.Initializer is null ? Store.Union(ptype, Store.Undefined) : ptype;
            if (p.Initializer is not null)
            {
                var init = CheckExpr(p.Initializer, ptype);
                CheckAssignable(init, ptype, p.Initializer);
                bodyType = RemoveFromUnion(ptype, x => x.Kind == TypeKind.Undefined);
                if (bodyType.Kind == TypeKind.Never)
                {
                    bodyType = ptype;
                }
            }

            var bt = bodyType;
            BindPatternParam(p.Name, bt, info.Scope, p);
            foreach (var d in p.Decorators)
            {
                CheckDecorator(d);
            }
        }
    }

    private void BindPatternParam(Expression pattern, TypeSymbol type, Scope scope, Node decl)
    {
        // a body checked again, after a check that was only tried, binds its parameters again
        foreach (var name in PatternNames(pattern))
        {
            if (scope.Symbols.TryGetValue(name.Name, out var bound) && bound.Decl is VariableDeclarator earlier && ReferenceEquals(earlier.Name, pattern))
            {
                scope.Symbols.Remove(name.Name);
            }
        }

        var holder = new VariableDeclarator { Name = pattern, Span = decl.Span };
        BindPattern(pattern, () => type, scope, VariableKind.Let, null, topLevel: false, holder);
        if (pattern is ObjectBindingPattern op && type.Kind == TypeKind.Union)
        {
            TieToSource(op, () => type, scope);
        }

        if (pattern is not Identifier)
        {
            foreach (var n in PatternNames(pattern))
            {
                scope.Symbols[n.Name].GetValueType();
            }
        }
        else
        {
            var s = scope.Symbols[((Identifier)pattern).Name];
            s.Kind.ToString();
            s.SetValueType(type);
        }
    }

    private TypeSymbol FinishReturn(FnInfo info, FnCtx fn, bool endReachable, Node at)
    {
        if (info.ReturnAnnotated)
        {
            var declared = fn.DeclaredReturn ?? info.Sig.ReturnType;
            if (endReachable && !fn.IsGenerator)
            {
                var expected = fn.IsAsync ? (Store.AwaitedElement(declared) ?? declared) : declared;
                if (!AllowsImplicitReturn(expected) && !fn.IsConstructor)
                {
                    var span = info.Node switch
                    {
                        FunctionDeclaration f => f.ReturnType?.Span ?? f.Span,
                        FunctionExpression f => f.ReturnType?.Span ?? f.Span,
                        ArrowFunction a => a.ReturnType?.Span ?? a.Span,
                        MethodDeclaration m => m.ReturnType?.Span ?? m.Span,
                        AccessorDeclaration ad => ad.ReturnType?.Span ?? ad.Span,
                        _ => info.Node.Span,
                    };
                    if (fn.Returns.Count == 0 && !fn.HasBareReturn)
                    {
                        Err("TS2355", "A function whose declared type is neither 'undefined', 'void', nor 'any' must return a value.", span);
                    }
                    else
                    {
                        Err("TS2366", "Function lacks ending return statement and return type does not include 'undefined'.", span);
                    }
                }
            }

            return declared;
        }

        TypeSymbol ret;
        var returns = fn.Returns.Select(Store.Widen).ToList();
        if (PreserveLiteralReturn(fn.ContextualReturn))
        {
            returns = fn.Returns.ToList();
        }

        if (returns.Count == 0)
        {
            ret = fn.HasBareReturn || endReachable || fn.IsGenerator ? Store.Void : (fn.IsArrow ? Store.Never : Store.Void);
        }
        else
        {
            if (endReachable || fn.HasBareReturn)
            {
                returns.Add(Store.Undefined);
            }

            ret = Store.Union(returns);
        }

        if (fn.IsGenerator)
        {
            var y = fn.Yields.Count == 0 ? Store.Never : Store.Union(fn.Yields.Select(Store.Widen));
            ret = Store.GeneratorOf(y, returns.Count == 0 ? Store.Void : ret, Store.Unknown, fn.IsAsync);
        }
        else if (fn.IsAsync)
        {
            ret = Store.PromiseOf(Store.Awaited(ret));
        }

        return ret;
    }

    private static bool AllowsImplicitReturn(TypeSymbol t) =>
        t.Kind is TypeKind.Void or TypeKind.Any or TypeKind.Undefined or TypeKind.Unknown or TypeKind.Never ||
        (t.Kind == TypeKind.Union && t.Types.Any(x => x.Kind is TypeKind.Void or TypeKind.Any or TypeKind.Undefined or TypeKind.Unknown));

    private TypeSymbol InferReturnType(FnInfo info)
    {
        if (info.Checked || info.Inferred is not null && !info.Resolving)
        {
            return info.Inferred!;
        }

        if (info.Resolving)
        {
            // a call that is not part of a returned expression says nothing about the return type being worked out
            if (_ctx.Fn is { InReturn: false })
            {
                return Store.Error;
            }

            var name = info.Node switch { FunctionDeclaration f => f.Name?.Name, MethodDeclaration m => PropertyKeyName(m.Name), _ => null } ?? "function";
            Err("TS7023", $"'{name}' implicitly has return type 'any' because it does not have a return type annotation and is referenced directly or indirectly in one of its return expressions.", info.Node.Span);
            return Store.Error;
        }

        return CheckFunctionBody(info, info.Ctx);
    }

    // ---------- classes ----------

    private sealed class ClassState
    {
        public TypeSymbol Decl { get; init; } = null!;

        public TypeSymbol Static { get; init; } = null!;

        public IClassLike Node { get; init; } = null!;

        public Scope Scope { get; init; } = null!;

        public Ctx Ctx { get; init; } = null!;

        public bool Resolved { get; set; }

        /// <summary>Interfaces of the same name, whose members the instance also has.</summary>
        public List<InterfaceDeclaration> Interfaces { get; set; } = [];

        /// <summary>The namespace the class merges with, if any.</summary>
        public Func<NamespaceInfo?>? Namespace { get; set; }

        public TypeSymbol? BaseInstance { get; set; }

        public TypeSymbol? BaseStatic { get; set; }

        public List<TypeSymbol> Implements { get; } = [];

        public TypeSymbol Self { get; set; } = null!;
    }

    private readonly Dictionary<TypeSymbol, ClassState> _classStates = [];

    private void BindClass(ClassDeclaration cd, Scope scope, bool topLevel)
    {
        string name = cd.Name?.Name ?? "default";
        Sym sym;
        if (cd.Name is not null && scope.Symbols.TryGetValue(name, out var declared) && declared.Kind == SymKind.Interface && !declared.HasValue)
        {
            // an interface of the same name adds its members to the class
            sym = new Sym(name, SymKind.Class, this) { Decl = cd, Span = cd.Name.Span };
            sym.InterfaceDecls.AddRange(declared.InterfaceDecls);
            scope.Symbols[name] = sym;
            TopLevelDeclared.RemoveAll(x => ReferenceEquals(x.Item2, declared));
            foreach (string exported in ExportMap.Where(x => ReferenceEquals(x.Value, declared)).Select(x => x.Key).ToList())
            {
                ExportMap[exported] = sym;
            }
        }
        else if (cd.Name is not null)
        {
            sym = Declare(scope, name, SymKind.Class, cd);
        }
        else
        {
            sym = new Sym(name, SymKind.Class, this) { Decl = cd, Span = cd.Span };
        }

        sym.HasValue = true;
        sym.HasType = true;
        sym.Doc = DocOf(cd);
        var ctx = _ctx with { Scope = scope };
        var state = new Guarded<ClassState>(() => Run(ctx with { Flow = Flow.Empty() }, () =>
        {
            var created = CreateClassState(cd, name, scope, sym.Doc, sym);
            created.Namespace = () => sym.Namespace;
            created.Interfaces = sym.InterfaceDecls;
            return created;
        }), () => throw new InvalidOperationException($"class '{name}' is being created while it is created"));
        sym.TypeThunk = () => state.Value.Decl;
        sym.ValueThunk = () => state.Value.Static;
        if (topLevel && cd.Name is not null)
        {
            TopLevelDeclared.Add((name, sym));
        }

        if (cd.IsExported)
        {
            bool isDefault = (cd.Modifiers & Modifiers.Default) != 0;
            ExportMap[isDefault ? "default" : name] = sym;
            if (isDefault && cd.Name is not null)
            {
                scope.Symbols[name] = sym;
            }
        }
    }

    internal TypeSymbol CreateClass(IClassLike node, string name, Scope outer, DocInfo doc)
    {
        return CreateClassState(node, name, outer, doc).Decl;
    }

    private ClassState CreateClassState(IClassLike node, string name, Scope outer, DocInfo doc, Sym? declaring = null)
    {
        var decl = Store.Create(TypeKind.Class);
        decl.Name = name;
        decl.Span = ((Node)node).Span;
        decl.ModulePath = Path;
        decl.IsKept = IsLib;
        decl.Doc = doc;
        decl.IsAbstract = node is ClassDeclaration { IsAbstract: true };
        var staticSide = Store.NewObject([], [], [], null, null, []);
        staticSide.InstanceType = decl;
        staticSide.Doc = doc;
        staticSide.Span = decl.Span;
        decl.StaticSide = staticSide;
        var cscope = new Scope(outer);
        ClassState state = null!;
        bool declared = false;
        try
        {
            Run(_ctx with { Scope = cscope }, () => DeclareTypeParams(node.TypeParameters, cscope, listed =>
            {
                decl.TypeParameters = listed;
                var self = listed.Count == 0 ? decl : Store.Reference(decl, listed);
                var thisTp = Store.ThisParamOf(decl);
                thisTp.Constraint = self;
                cscope.TypeParamsInScope = [.. cscope.TypeParamsInScope, thisTp];
                var classes = _ctx.Classes.Append(decl).ToList();
                var ctx = _ctx with { Scope = cscope, Classes = classes, This = self, Flow = Flow.Empty(), Fn = null };
                state = new ClassState { Decl = decl, Static = staticSide, Node = node, Scope = cscope, Ctx = ctx, Self = self };
                _classStates[decl] = state;
                decl.Resolver = _ => ResolveClassMembers(state);
                staticSide.Resolver = _ => ResolveClassMembers(state);
                // generic classes: the static side carries the class's type parameters in its construct signatures
                staticSide.OuterTypeParameters = [];
                declaring?.SetDeclaredType(decl);
            }));
            declared = true;
        }
        finally
        {
            if (!declared)
            {
                declaring?.SetDeclaredType(null);
            }
        }

        return state;
    }

    private void ResolveClassMembers(ClassState st)
    {
        if (st.Resolved)
        {
            return;
        }

        st.Resolved = true;
        bool read = false;
        try
        {
            ReadClassMembers(st);
            read = true;
        }
        finally
        {
            // not a catch that throws again: see DeepSource
            if (!read)
            {
                st.Resolved = false;
                st.Implements.Clear();
            }
        }
    }

    private void ReadClassMembers(ClassState st)
    {
        var decl = st.Decl;
        var node = st.Node;
        Run(st.Ctx, () =>
        {
            // base class
            if (node.Extends is { } heritage)
            {
                ResolveBase(st, heritage);
            }

            foreach (var im in node.Implements)
            {
                st.Implements.Add(ResolveType(im));
            }

            var instMembers = new List<MemberSymbol>();
            var statMembers = new List<MemberSymbol>();
            var ctorGroup = new List<ConstructorDeclaration>();
            IndexInfo? stringIndex = null, numberIndex = null;
            var methodGroups = new Dictionary<string, List<MethodDeclaration>>();
            var accessorGroups = new Dictionary<string, List<AccessorDeclaration>>();
            var order = new List<(string Key, bool IsStatic, string Kind)>();
            foreach (var m in node.Members)
            {
                switch (m)
                {
                    case PropertyDeclaration pd:
                        {
                            string? key = PropertyKeyName(pd.Name);
                            if (key is null)
                            {
                                Unsupported("Property name", pd);
                                break;
                            }

                            var member = MakeFieldMember(st, pd, key);
                            (pd.IsStatic ? statMembers : instMembers).Add(member);
                            break;
                        }

                    case MethodDeclaration md:
                        {
                            string? key = PropertyKeyName(md.Name);
                            if (key is null)
                            {
                                Unsupported("Method name", md);
                                break;
                            }

                            string gk = (md.IsStatic ? "s:" : "i:") + key;
                            if (!methodGroups.TryGetValue(gk, out var g))
                            {
                                methodGroups[gk] = g = [];
                                order.Add((key, md.IsStatic, "m"));
                            }

                            g.Add(md);
                            break;
                        }

                    case AccessorDeclaration ad:
                        {
                            string? key = PropertyKeyName(ad.Name);
                            if (key is null)
                            {
                                Unsupported("Accessor name", ad);
                                break;
                            }

                            string gk = (ad.IsStatic ? "s:" : "i:") + key;
                            if (!accessorGroups.TryGetValue(gk, out var g))
                            {
                                accessorGroups[gk] = g = [];
                                order.Add((key, ad.IsStatic, "a"));
                            }

                            g.Add(ad);
                            PairAccessors(g);
                            break;
                        }

                    case ConstructorDeclaration cd:
                        ctorGroup.Add(cd);
                        break;
                    case IndexSignature isg:
                        {
                            var kt = isg.Parameters[0].Type is null ? Store.String : ResolveType(isg.Parameters[0].Type!);
                            var vt = isg.Type is null ? Store.Error : ResolveType(isg.Type);
                            if (kt.Kind == TypeKind.Number)
                            {
                                numberIndex = new IndexInfo(kt, vt, isg.IsReadonly);
                            }
                            else
                            {
                                stringIndex = new IndexInfo(kt, vt, isg.IsReadonly);
                            }

                            break;
                        }
                }
            }

            foreach (var (key, isStatic, kind) in order)
            {
                string gk = (isStatic ? "s:" : "i:") + key;
                if (kind == "m")
                {
                    var g = methodGroups[gk];
                    var member = MakeMethodMember(st, g, key, isStatic);
                    (isStatic ? statMembers : instMembers).Add(member);
                }
                else
                {
                    var g = accessorGroups[gk];
                    (isStatic ? statMembers : instMembers).Add(MakeAccessorMember(st, g, key, isStatic));
                }
            }

            // constructor and parameter properties
            var ctorSigs = new List<SignatureSymbol>();
            var impl = ctorGroup.FirstOrDefault(c => c.Body is not null);
            if (impl is not null)
            {
                foreach (var p in impl.Parameters.Where(p => p.IsParameterProperty && p.Name is Identifier))
                {
                    var param = p;
                    string pn = ((Identifier)p.Name).Name;
                    var infoLazy = new Lazy<FnInfo>(() => GetCtorInfo(st, impl));
                    var member = new MemberSymbol(Session.Universe, pn, () => Run(st.Ctx, () => param.Type is not null ? ResolveType(param.Type) : (param.Initializer is not null ? Store.Widen(CheckExpr(param.Initializer, null)) : Store.Error)))
                    {
                        Access = param.Access == Modifiers.Public && (param.Modifiers & Modifiers.Public) == 0 ? AccessLevel.Public : ToAccess(param.Access),
                        IsReadonly = param.IsReadonly,
                        IsOptional = param.IsOptional,
                        Kind = MemberKind.Property,
                        Owner = decl,
                        Span = param.Span,
                        Doc = MemberDoc(param.JsDoc, param.Decorators),
                        Declaration = param,
                    };
                    instMembers.Add(member);
                }
            }

            var ctorInfos = ctorGroup.Count == 0 ? [] : (ctorGroup.Any(c => c.Body is null) ? ctorGroup.Where(c => c.Body is null) : ctorGroup).Select(c => GetCtorInfo(st, c)).ToList();
            foreach (var ci in ctorInfos)
            {
                ctorSigs.Add(ci.Sig);
            }

            if (ctorSigs.Count == 0)
            {
                if (st.BaseStatic is { } bs && bs.ConstructSignatures.Count > 0)
                {
                    foreach (var bsig in bs.ConstructSignatures)
                    {
                        // `extends Base<X>` has already said what the base's own type parameters are
                        var given = bsig.TypeParameters.Count > 0 && st.BaseInstance?.TypeArguments is { } a && a.Count == bsig.TypeParameters.Count ? a : null;
                        var s2 = Store.CloneSignature(bsig);
                        if (given is not null)
                        {
                            s2.TypeParameters = [];
                            s2 = Store.CloneSignature(Store.SubstituteSignature(s2, new TypeMapper(bsig.TypeParameters, given)));
                        }

                        s2.TypeParameters = given is not null ? decl.TypeParameters : decl.TypeParameters.Concat(bsig.TypeParameters.Where(tp => !decl.TypeParameters.Contains(tp))).ToList();
                        s2.ReturnType = st.Self;
                        ctorSigs.Add(s2);
                    }
                }
                else
                {
                    ctorSigs.Add(new SignatureSymbol { TypeParameters = decl.TypeParameters, ReturnType = st.Self, Span = decl.Span });
                }
            }
            else
            {
                foreach (var s in ctorSigs)
                {
                    s.TypeParameters = decl.TypeParameters;
                    s.ReturnType = st.Self;
                }
            }

            foreach (var m in instMembers)
            {
                m.Owner = decl;
            }

            foreach (var m in statMembers)
            {
                m.Owner = decl;
            }

            List<TypeSymbol> bases = st.BaseInstance is null ? [] : [st.BaseInstance];
            if (st.Interfaces.Count > 0)
            {
                foreach (var inherited in st.Interfaces.SelectMany(d => d.Extends))
                {
                    var extended = ResolveType(inherited);
                    if (!extended.IsError)
                    {
                        bases.Add(extended);
                    }
                }

                var merged = ResolveTypeLiteral([.. st.Interfaces.SelectMany(d => d.Members)], st.Interfaces[0]);
                var own = instMembers.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var m in merged.OwnMembersRaw.Where(m => !own.Contains(m.Name)))
                {
                    m.Owner = decl;
                    instMembers.Add(m);
                }

                decl.CallSigsRaw = merged.CallSigsRaw;
                stringIndex ??= merged.StringIndexRaw;
                numberIndex ??= merged.NumberIndexRaw;
            }

            decl.OwnMembersRaw = instMembers;
            decl.BaseTypesRaw = bases;
            decl.StringIndexRaw = stringIndex;
            decl.NumberIndexRaw = numberIndex;
            var staticSide = st.Static;
            staticSide.OwnMembersRaw = st.Namespace?.Invoke() is { } space ? [.. statMembers, .. NamespaceMembers(space, statMembers)] : statMembers;
            staticSide.ConstructSigsRaw = ctorSigs;
            staticSide.BaseTypesRaw = st.BaseStatic is null ? [] : [st.BaseStatic];
            staticSide.ConstructorAccess = ctorGroup.Count == 0 ? AccessLevel.Public : ToAccess(ctorGroup[0].Access);
            return 0;
        });
    }

    // a mixin class is also everything its type-parameter base turns out to be
    private TypeSymbol ClassValueType(TypeSymbol cls, TypeSymbol staticSide) =>
        cls.MixinBase is { } mixed ? Store.Intersection(staticSide, mixed) : staticSide;

    private static AccessLevel ToAccess(Modifiers access) => access switch
    {
        Modifiers.Private => AccessLevel.Private,
        Modifiers.Protected => AccessLevel.Protected,
        _ => AccessLevel.Public,
    };

    private FnInfo GetCtorInfo(ClassState st, ConstructorDeclaration c)
    {
        if (_fnInfos.TryGetValue(c, out var existing))
        {
            return existing;
        }

        return FixCtor(Run(st.Ctx, () => GetFn(c, [], c.Parameters, null, false, false, MemberDoc(c.JsDoc, c.Decorators), true, null)), c);
    }

    private FnInfo FixCtor(FnInfo info, ConstructorDeclaration c)
    {
        if (!info.ReturnAnnotated)
        {
            info.Sig.CancelDeferred();
            info.Sig.ReturnType = Store.Void;
        }

        return info;
    }

    private void ResolveBase(ClassState st, HeritageClause heritage)
    {
        var baseType = CheckExpr(heritage.Expression, null);
        if (baseType.IsError)
        {
            return;
        }

        IReadOnlyList<TypeSymbol> args = heritage.TypeArguments.Select(ResolveType).ToList();
        if (baseType.InstanceType is { } inst && baseType.Kind == TypeKind.Object)
        {
            var decl = inst.Declaration;
            if (decl.Kind == TypeKind.Enum)
            {
                Err("TS2507", $"Type '{baseType}' is not a constructor function type.", heritage);
                return;
            }

            if (decl.TypeParameters.Count > 0)
            {
                args = args.Count == decl.TypeParameters.Count ? args : ResolveTypeArgumentsFromTypes(decl.TypeParameters, args, heritage);
                st.BaseInstance = Store.Reference(decl, args);
            }
            else
            {
                if (args.Count > 0)
                {
                    Err("TS2315", $"Type '{decl.Name}' is not generic.", heritage);
                }

                st.BaseInstance = decl;
            }

            st.BaseStatic = baseType;
            if (st.BaseInstance is not null && IsOrDerives(st.BaseInstance, st.Decl))
            {
                Err("TS2506", $"'{st.Decl.Name}' is referenced directly or indirectly in its own base expression.", heritage);
                st.BaseInstance = null;
            }
            else if (st.BaseInstance is not null)
            {
                Session.ClassBases[st.Decl] = st.BaseInstance;
            }

            return;
        }

        // constructor-typed values (mixins, lib classes declared as `declare var X: XConstructor`)
        TypeSymbol? mixed = null;
        if (baseType.Kind == TypeKind.TypeParameter && baseType.Constraint is { ConstructSignatures.Count: > 0 } bound)
        {
            mixed = baseType;
            baseType = bound;
        }

        var sigs = baseType.ConstructSignatures;
        if (sigs.Count == 0)
        {
            Err("TS2507", $"Type '{baseType}' is not a constructor function type.", heritage);
            return;
        }

        var sig = sigs.FirstOrDefault(s => s.TypeParameters.Count == args.Count) ?? sigs[0];
        var ret = sig.ReturnType;
        if (sig.TypeParameters.Count > 0)
        {
            var mapper = new TypeMapper(sig.TypeParameters, args.Count == sig.TypeParameters.Count ? args : sig.TypeParameters.Select(_ => Store.Unknown).ToList());
            ret = Store.Substitute(ret, mapper);
        }

        st.BaseInstance = ret;
        st.BaseStatic = baseType;
        st.Decl.MixinBase = mixed;
    }

    private List<TypeSymbol> ResolveTypeArgumentsFromTypes(IReadOnlyList<TypeSymbol> tps, IReadOnlyList<TypeSymbol> given, Node at)
    {
        int required = tps.Count(t => t.Default is null);
        if (given.Count < required || given.Count > tps.Count)
        {
            Err("TS2314", $"Generic type requires {required} to {tps.Count} type argument(s).", at);
        }

        var list = new List<TypeSymbol>(given);
        for (int i = given.Count; i < tps.Count; i++)
        {
            list.Add(tps[i].Default is { } d ? Store.Substitute(d, new TypeMapper(tps.Take(i).ToList(), list.ToList())) : Store.Error);
        }

        return list.Take(tps.Count).ToList();
    }

    private bool IsOrDerives(TypeSymbol t, TypeSymbol decl)
    {
        // further than classes can nest, so that only a chain that goes round is called one
        for (int depth = 0; depth < 8192; depth++)
        {
            if (ReferenceEquals(t.Declaration, decl))
            {
                return true;
            }

            // session-wide: a base chain can pass through classes of other modules (a.ts and b.ts extending each other)
            if (!Session.ClassBases.TryGetValue(t.Declaration, out var next))
            {
                return false;
            }

            t = next;
        }

        return true;
    }

    private MemberSymbol MakeFieldMember(ClassState st, PropertyDeclaration pd, string key)
    {
        var ctx = pd.IsStatic ? StaticCtx(st) : MemberCtx(st);
        var member = new MemberSymbol(Session.Universe, key, () => Run(ctx, () =>
        {
            if (pd.Type is not null)
            {
                return ResolveType(pd.Type);
            }

            if (pd.Initializer is not null)
            {
                var t = CheckExpr(pd.Initializer, null);
                return Store.Regular2(pd.IsReadonly ? t : Store.Widen(t));
            }

            Err("TS7008", $"Member '{key}' implicitly has an 'any' type.", pd.Name.Span);
            return Store.Error;
        }))
        {
            Access = pd.Name is PrivateIdentifier ? AccessLevel.Private : ToAccess(pd.Access),
            IsReadonly = pd.IsReadonly,
            IsOptional = pd.IsOptional,
            IsStatic = pd.IsStatic,
            IsAbstract = (pd.Modifiers & Modifiers.Abstract) != 0,
            IsPrivateName = pd.Name is PrivateIdentifier,
            Kind = MemberKind.Property,
            Doc = MemberDoc(pd.JsDoc, pd.Decorators),
            Span = pd.Name.Span,
            Declaration = pd,
            OnCircular = () =>
            {
                Err("TS7022", $"'{key}' implicitly has type 'any' because it does not have a type annotation and is referenced directly or indirectly in its own initializer.", pd.Name.Span);
                return Store.Error;
            },
        };
        return member;
    }

    // in a static member `super` is the base class itself, elsewhere it is the base instance
    private static Ctx StaticCtx(ClassState st) => st.Ctx with { This = st.Static, SuperInstance = st.BaseStatic };

    private static Ctx MemberCtx(ClassState st) => st.Ctx with { SuperInstance = st.BaseInstance };

    private MemberSymbol MakeMethodMember(ClassState st, List<MethodDeclaration> group, string key, bool isStatic)
    {
        var first = group[0];
        var ctx = isStatic ? StaticCtx(st) : st.Ctx;
        var member = new MemberSymbol(Session.Universe, key, () => Run(ctx, () =>
        {
            var infos = group.Select(m => MethodInfo(m, ctx)).ToList();
            var withBody = infos.Where(i => ((MethodDeclaration)i.Node).Body is not null).ToList();
            var overloads = infos.Where(i => ((MethodDeclaration)i.Node).Body is null).ToList();
            var chosen = overloads.Count > 0 ? overloads : (withBody.Count > 0 ? withBody : infos);
            return Store.NewObject([], chosen.Select(i => i.Sig).ToList(), [], null, null, ctx.Scope.TypeParamsInScope);
        }))
        {
            Access = first.Name is PrivateIdentifier ? AccessLevel.Private : ToAccess(first.Access),
            IsOptional = first.IsOptional,
            IsStatic = isStatic,
            IsAbstract = (first.Modifiers & Modifiers.Abstract) != 0,
            IsPrivateName = first.Name is PrivateIdentifier,
            Kind = MemberKind.Method,
            IsGetterOnly = true,
            Doc = MemberDoc(group.Select(g => g.JsDoc).FirstOrDefault(d => d is not null), group.SelectMany(g => g.Decorators).ToList()),
            Span = first.Name.Span,
            Declaration = first,
        };
        return member;
    }

    private FnInfo MethodInfo(MethodDeclaration m, Ctx ctx)
    {
        if (_fnInfos.TryGetValue(m, out var existing))
        {
            return existing;
        }

        var info = Run(ctx, () => GetFn(m, m.TypeParameters, m.Parameters, m.ReturnType, m.IsAsync, m.IsGenerator, MemberDoc(m.JsDoc, m.Decorators), true));
        if (m.ReturnType is null && m.Body is null)
        {
            // overload/abstract signature without annotation
            info.Sig.CancelDeferred();
            info.Sig.ReturnType = Store.Error;
            Err("TS7010", "Signature lacks a return type annotation, which implicitly has an 'any' return type.", m);
        }

        return info;
    }

    private MemberSymbol MakeAccessorMember(ClassState st, List<AccessorDeclaration> group, string key, bool isStatic)
    {
        var getter = group.FirstOrDefault(a => a.IsGetter);
        var setter = group.FirstOrDefault(a => !a.IsGetter);
        var first = group[0];
        var ctx = isStatic ? StaticCtx(st) : st.Ctx;
        var member = new MemberSymbol(Session.Universe, key, () => Run(ctx, () =>
        {
            if (getter is not null)
            {
                return AccessorInfo(getter, ctx).Sig.ReturnType;
            }

            var sinfo = AccessorInfo(setter!, ctx);
            return sinfo.Sig.Parameters.Count > 0 ? sinfo.Sig.Parameters[0].Type : Store.Error;
        }))
        {
            Access = first.Name is PrivateIdentifier ? AccessLevel.Private : ToAccess(first.Access),
            IsStatic = isStatic,
            IsPrivateName = first.Name is PrivateIdentifier,
            IsReadonly = setter is null,
            IsGetterOnly = setter is null,
            IsAbstract = (first.Modifiers & Modifiers.Abstract) != 0,
            Kind = MemberKind.Accessor,
            Doc = MemberDoc(group.Select(g => g.JsDoc).FirstOrDefault(d => d is not null), group.SelectMany(g => g.Decorators).ToList()),
            Span = first.Name.Span,
            Declaration = first,
        };
        return member;
    }

    private readonly Dictionary<AccessorDeclaration, AccessorDeclaration> _getterOf = [];

    private void PairAccessors(IEnumerable<AccessorDeclaration> group)
    {
        var getter = group.FirstOrDefault(a => a.IsGetter);
        if (getter is not null)
        {
            foreach (var setter in group.Where(a => !a.IsGetter))
            {
                _getterOf[setter] = getter;
            }
        }
    }

    /// <summary>A setter with an unannotated value takes the type its getter returns.</summary>
    private SignatureSymbol? SetterContext(AccessorDeclaration a, Ctx ctx)
    {
        if (a.Parameters is not [{ Type: null }] || !_getterOf.TryGetValue(a, out var getter))
        {
            return null;
        }

        var type = AccessorInfo(getter, ctx).Sig.ReturnType;
        return new SignatureSymbol { Parameters = [new ParameterSymbol("value", type)], ReturnType = Store.Void };
    }

    private FnInfo AccessorInfo(AccessorDeclaration a, Ctx ctx)
    {
        DeepSource.Check();
        if (_fnInfos.TryGetValue(a, out var existing))
        {
            return existing;
        }

        var contextual = SetterContext(a, ctx);
        return Run(ctx, () => GetFn(a, [], a.Parameters, a.IsGetter ? a.ReturnType : null, false, false, MemberDoc(a.JsDoc, a.Decorators), true, contextual));
    }

    // ---------- interfaces ----------

    private void BindInterface(InterfaceDeclaration id, Scope scope, bool topLevel)
    {
        string name = id.Name.Name;
        Sym sym;
        if (scope.Symbols.TryGetValue(name, out var existing) && existing.Kind == SymKind.Class)
        {
            existing.InterfaceDecls.Add(id);
            if (id.IsExported)
            {
                ExportMap[(id.Modifiers & Modifiers.Default) != 0 ? "default" : name] = existing;
            }

            return;
        }

        if (existing is { InterfaceDecls.Count: > 0 })
        {
            sym = existing;
            sym.InterfaceDecls.Add(id);
        }
        else
        {
            sym = MergeTarget(scope, name, true) ?? Declare(scope, name, SymKind.Interface, id);
            sym.HasType = true;
            sym.InterfaceDecls.Add(id);
            var ctx = _ctx with { Scope = scope };
            var s = sym;
            sym.TypeThunk = () => Run(ctx with { Flow = Flow.Empty() }, () => CreateInterface(s, scope));
            if (topLevel)
            {
                TopLevelDeclared.Add((name, sym));
            }
        }

        sym.Doc = DocOf(sym.InterfaceDecls.FirstOrDefault(d => d.JsDoc is not null) ?? id);
        if (id.IsExported)
        {
            ExportMap[(id.Modifiers & Modifiers.Default) != 0 ? "default" : name] = sym;
        }
    }

    private TypeSymbol CreateInterface(Sym sym, Scope outer)
    {
        var decls = sym.InterfaceDecls;
        var first = decls[0];
        var t = Store.Create(TypeKind.Interface);
        t.Name = sym.Name;
        t.Span = first.Span;
        t.ModulePath = Path;
        t.IsKept = IsLib;
        t.Doc = sym.Doc;
        var iscope = new Scope(outer);
        var ictx = _ctx with { Scope = iscope, Classes = _ctx.Classes.Append(t).ToList(), Flow = Flow.Empty(), Fn = null, This = null };
        t.Resolver = self => Run(ictx, () =>
        {
            var bases = new List<TypeSymbol>();
            var members = new List<MemberNode>();
            var checks = new List<Action>();
            var outerChecks = _heritageChecks;
            _heritageChecks = checks;
            try
            {
                foreach (var d in decls)
                {
                    foreach (var e in d.Extends)
                    {
                        var bt = ResolveType(e);
                        if (!bt.IsError)
                        {
                            bases.Add(bt);
                        }
                    }

                    members.AddRange(d.Members);
                }
            }
            finally
            {
                _heritageChecks = outerChecks;
            }

            var obj = ResolveTypeLiteral(members, first);
            foreach (var m in obj.OwnMembersRaw)
            {
                m.Owner = self;
            }

            self.OwnMembersRaw = obj.OwnMembersRaw;
            self.CallSigsRaw = obj.CallSigsRaw;
            self.ConstructSigsRaw = obj.ConstructSigsRaw;
            self.StringIndexRaw = obj.StringIndexRaw;
            self.NumberIndexRaw = obj.NumberIndexRaw;
            self.BaseTypesRaw = bases;
            foreach (var check in checks)
            {
                check();
            }

            return 0;
        });
        bool declared = false;
        try
        {
            Run(ictx, () => DeclareTypeParams(first.TypeParameters, iscope, listed =>
            {
                t.TypeParameters = listed;
                var ithis = Store.ThisParamOf(t);
                ithis.Constraint = listed.Count == 0 ? t : Store.Reference(t, listed);
                iscope.TypeParamsInScope = [.. iscope.TypeParamsInScope, ithis];
                sym.SetDeclaredType(t);
            }));
            declared = true;
        }
        finally
        {
            if (!declared)
            {
                sym.SetDeclaredType(null);
            }
        }

        return t;
    }

    // ---------- enums ----------

    private void BindEnum(EnumDeclaration ed, Scope scope, bool topLevel)
    {
        if (scope.Symbols.TryGetValue(ed.Name.Name, out var first) && first.Kind == SymKind.Enum && first.EnumDecls.Count > 0)
        {
            if (first.EnumDecls[0].IsConst != ed.IsConst)
            {
                Err("TS2473", "Enum declarations can only merge with namespace or other enum declarations.", ed.Name.Span);
            }

            first.EnumDecls.Add(ed);
            if (ed.IsExported)
            {
                ExportMap[ed.Name.Name] = first;
            }

            return;
        }

        var sym = Declare(scope, ed.Name.Name, SymKind.Enum, ed);
        sym.EnumDecls.Add(ed);
        sym.HasType = true;
        sym.HasValue = true;
        sym.IsReadonlyBinding = true;
        sym.Doc = DocOf(ed);
        var ctx = _ctx with { Scope = scope };
        var lazy = new Guarded<TypeSymbol>(() => Run(ctx with { Flow = Flow.Empty() }, () => CreateEnum(sym.EnumDecls, sym.Doc)), () =>
        {
            Err("TS2651", $"Enum '{ed.Name.Name}' has members that circularly reference each other.", ed.Name.Span);
            return Store.Error;
        });
        sym.TypeThunk = () => lazy.Value;
        sym.ValueThunk = () => lazy.Value is var cls && cls.StaticSide is { } side ? ClassValueType(cls, side) : Store.Error;
        if (topLevel)
        {
            TopLevelDeclared.Add((ed.Name.Name, sym));
        }

        if (ed.IsExported)
        {
            ExportMap[ed.Name.Name] = sym;
        }
    }

    private TypeSymbol CreateEnum(List<EnumDeclaration> parts, DocInfo doc)
    {
        var ed = parts[0];
        var en = Store.Create(TypeKind.Enum);
        en.Name = ed.Name.Name;
        en.Span = ed.Span;
        en.Doc = doc;
        en.ModulePath = Path;
        en.IsKept = IsLib;
        en.IsConst = ed.IsConst;
        var members = new List<TypeSymbol>();
        var memberSyms = new List<MemberSymbol>();
        var values = new Dictionary<string, object>();
        bool anyNumeric = false;
        bool omitted = false;
        foreach (var part in parts)
        {
            double next = 0;
            bool nextKnown = true;
            if (part.Members.Count > 0 && part.Members[0].Initializer is null)
            {
                if (omitted)
                {
                    Err("TS2432", "In an enum with multiple declarations, only one declaration can omit an initializer for its first enum element.", part.Members[0]);
                }

                omitted = true;
            }

            foreach (var m in part.Members)
            {
                string key = m.Name is Identifier i ? i.Name : ((LiteralExpression)m.Name).Value;
                object value;
                if (m.Initializer is not null)
                {
                    var ev = EvalEnumConst(m.Initializer, values, ed.Name.Name);
                    // earlier members are in scope by bare name inside later initializers (`C = A | B`); constants need no further check
                    TypeSymbol? it = null;
                    if (ev is null)
                    {
                        var initScope = new Scope(_ctx.Scope);
                        foreach (var pm in memberSyms)
                        {
                            var psym = new Sym(pm.Name, SymKind.Variable, this) { HasValue = true, IsConst = true };
                            psym.SetValueType(pm.Type);
                            initScope.Symbols[pm.Name] = psym;
                        }

                        it = InScope(initScope, () => CheckExpr(m.Initializer, null));
                    }

                    if (ev is not null)
                    {
                        value = ev;
                        nextKnown = ev is double;
                        if (ev is double dv)
                        {
                            next = dv + 1;
                        }
                    }
                    else
                    {
                        if (it is not null && !Store.IsAssignable(it, Store.Number) && !Store.IsAssignable(it, Store.String))
                        {
                            Err("TS2553", "Computed values are not permitted in an enum with string valued members.", m.Initializer);
                        }

                        value = (double)members.Count;
                        nextKnown = false;
                        next = members.Count + 1;
                    }
                }
                else
                {
                    if (!nextKnown)
                    {
                        Err("TS1061", "Enum member must have initializer.", m);
                    }

                    value = next;
                    next += 1;
                }

                if (value is not string)
                {
                    anyNumeric = true;
                }

                values[key] = value;
                var mt = Store.Create(TypeKind.EnumMember);
                mt.Name = key;
                mt.IsKept = IsLib;
                mt.Value = value;
                mt.Target = en;
                mt.Span = m.Span;
                mt.Doc = BuildDoc(m.JsDoc, []);
                members.Add(mt);
                var captured = mt;
                memberSyms.Add(new MemberSymbol(key, Store.Fresh(captured)) { IsReadonly = true, Kind = MemberKind.Property, Doc = mt.Doc, Span = m.Span, Declaration = m });
            }
        }

        en.Types = members;
        var obj = Store.NewObject(memberSyms, [], [], null, anyNumeric && !ed.IsConst ? new IndexInfo(Store.Number, Store.String, true) : null, []);
        obj.InstanceType = en;
        obj.Doc = doc;
        en.StaticSide = obj;
        foreach (var ms in memberSyms)
        {
            ms.Owner = en;
        }

        return en;
    }

    private static object? EvalEnumConst(Expression e, Dictionary<string, object> prior, string? enumName = null)
    {
        DeepSource.Check();
        switch (e)
        {
            case LiteralExpression { Kind: LiteralKind.Number } n: return n.Number;
            case LiteralExpression { Kind: LiteralKind.String } s: return s.Value;
            case ParenthesizedExpression p: return EvalEnumConst(p.Expression, prior, enumName);
            case Identifier id when prior.TryGetValue(id.Name, out var v): return v;
            case MemberExpression { Object: Identifier eo, Property: Identifier pn } when eo.Name == enumName && prior.TryGetValue(pn.Name, out var mv): return mv;
            case UnaryExpression u when EvalEnumConst(u.Operand, prior, enumName) is double d:
                return u.Operator switch { "-" => -d, "+" => d, "~" => (double)~(int)d, _ => null };
            case BinaryExpression b:
                {
                    var l = EvalEnumConst(b.Left, prior, enumName);
                    var r = EvalEnumConst(b.Right, prior, enumName);
                    if (l is string ls && r is string rs && b.Operator == "+")
                    {
                        return ls + rs;
                    }

                    if (l is double x && r is double y)
                    {
                        return b.Operator switch
                        {
                            "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, "%" => x % y, "**" => Math.Pow(x, y),
                            "<<" => (double)((int)x << (int)y), ">>" => (double)((int)x >> (int)y), ">>>" => (double)((uint)(int)x >> (int)y),
                            "&" => (double)((int)x & (int)y), "|" => (double)((int)x | (int)y), "^" => (double)((int)x ^ (int)y),
                            _ => null,
                        };
                    }

                    return null;
                }
        }

        return null;
    }
}
