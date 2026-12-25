using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;
using Es = RecursiveAI.OneEcma.Syntax;
using F = RecursiveAI.OneEcma.Syntax.SyntaxFactory;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>
/// Classes. TS-only features are lowered here: parameter properties become <c>this.x = x</c> after <c>super(...)</c>, <c>accessor</c> fields become a
/// private slot with get/set, access modifiers survive as <c>HostData</c> (class <see cref="TypeSymbol"/> members) and are enforced by the access guard,
/// and the host's marker decorators are metadata (they live in the symbols' <see cref="DocInfo"/>) while other decorators apply at run
/// time through <see cref="LoweringHooks.DecorateName"/>.
/// </summary>
internal sealed partial class Lowerer
{
    private bool IsMetadataDecorator(Decorator d) =>
        d.Name is { } name && (_extension.AskTransientMarkers().Contains(name) || _extension.AskLinkMarkers().Contains(name));

    private IEnumerable<Decorator> RuntimeDecorators(IEnumerable<Decorator> ds) => ds.Where(d => !IsMetadataDecorator(d));

    private bool HasRuntimeDecorators(IClassLike c) =>
        RuntimeDecorators(c.Decorators).Any() || c.Members.Any(m => m is MemberNode mn && RuntimeDecorators(mn.Decorators).Any());

    private Es.ClassNode LowerClass(IClassLike c, Node node)
    {
        _classNames.Add(c.Name?.Name);
        var saved = (_instrumentation, _fieldInits, _activationThis, _frame);
        _instrumentation = _m.ClassOf(node) is { } type ? _extension.AskInstrument(type) : null;
        _fieldInits = [];
        _activationThis = false;
        _frame = false;
        try
        {
            var members = new List<Es.Node>();
            foreach (var m in c.Members)
            {
                LowerMember(m, c, members);
            }

            if (_fieldInits.Count > 0)
            {
                members.Add(FieldInitMethod(_fieldInits, Sp(node)));
            }

            return F.Class(
                c.Name is null ? null : F.Identifier(c.Name.Name, Sp(c.Name)),
                c.Extends is null ? null : Lower(c.Extends.Expression),
                members,
                Sp(node),
                false,
                _m.ClassOf(node));
        }
        finally
        {
            (_instrumentation, _fieldInits, _activationThis, _frame) = saved;
            _classNames.RemoveAt(_classNames.Count - 1);
        }
    }

    private Es.Expression LowerClassExpression(ClassExpression ce)
    {
        var cls = LowerClass(ce, ce);
        return HasRuntimeDecorators(ce) ? DecorateCall(cls, ce, ce) : cls;
    }

    private void LowerClassDeclaration(ClassDeclaration cd, List<Es.Node> into, bool topLevel)
    {
        if (cd.IsAmbient)
        {
            return;
        }

        bool isDefault = (cd.Modifiers & Modifiers.Default) != 0;
        bool decorated = HasRuntimeDecorators(cd);
        var cls = LowerClass(cd, cd);
        var span = Sp(cd);
        bool asVar = _cell && topLevel;
        if (!decorated && !asVar)
        {
            Es.Node decl = F.ClassDeclaration(cls, span);
            into.Add(cd.IsExported && !_cell && _namespace is null ? (isDefault ? F.ExportDefaultDeclaration(decl, span) : F.ExportNamedDeclaration(decl, [], null, [], span)) : decl);
            return;
        }

        // `var C = class C {...}` (a cell's top level, so a later cell can declare C again) or `let C = decorate(class C {...})`.
        string name = cd.Name?.Name ?? LoweringHooks.DefaultClass;
        Es.Expression value = decorated ? DecorateCall(cls, cd, cd) : cls;
        var vd = F.VariableDeclaration(asVar ? Es.VarKind.Var : Es.VarKind.Let, [F.VariableDeclarator(F.Identifier(name, span), value, span)], span);
        bool exports = cd.IsExported && !_cell && _namespace is null;
        if (exports && !isDefault)
        {
            into.Add(F.ExportNamedDeclaration(vd, [], null, [], span));
        }
        else
        {
            into.Add(vd);
            if (exports && isDefault)
            {
                into.Add(F.ExportDefaultDeclaration(F.Identifier(name, span), span));
            }
        }
    }

    // ---------- members ----------

    private void LowerMember(Node m, IClassLike c, List<Es.Node> into)
    {
        switch (m)
        {
            case SemicolonClassElement or IndexSignature:
                return;
            case StaticBlock sb:
                into.Add(F.StaticBlock(LowerList(sb.Body.Statements), Sp(sb)));
                return;
            case ConstructorDeclaration ctor:
                if (ctor.Body is not null)
                {
                    into.Add(LowerConstructor(ctor, c.Extends is not null));
                }

                return;
            case MethodDeclaration md:
                {
                    if (md.Body is null || (md.Modifiers & (Modifiers.Abstract | Modifiers.Declare)) != 0)
                    {
                        return;
                    }

                    var (k, comp) = PropKey(md.Name);
                    var fn = F.Function(null, LowerParams(md.Parameters), InstanceBody(md.Body, md.IsStatic, framed: true, asyncGen: md.IsAsync && md.IsGenerator, method: PublicName(md)), md.IsAsync, md.IsGenerator, false, Sp(md), false, _m.SignatureOf(md));
                    into.Add(F.MethodDefinition(Es.ClassMemberKind.Method, k, comp, md.IsStatic, fn, Sp(md)));
                    return;
                }

            case AccessorDeclaration ad:
                {
                    if (ad.Body is null || (ad.Modifiers & (Modifiers.Abstract | Modifiers.Declare)) != 0)
                    {
                        return;
                    }

                    var (k, comp) = PropKey(ad.Name);
                    var fn = F.Function(null, LowerParams(ad.Parameters), InstanceBody(ad.Body, ad.IsStatic, framed: !ad.IsGetter), false, false, false, Sp(ad), false, _m.SignatureOf(ad));
                    into.Add(F.MethodDefinition(ad.IsGetter ? Es.ClassMemberKind.Get : Es.ClassMemberKind.Set, k, comp, ad.IsStatic, fn, Sp(ad)));
                    return;
                }

            case PropertyDeclaration pd:
                LowerProperty(pd, c, into);
                return;
        }

        throw Cannot($"cannot lower class member {m.GetType().Name}", m);
    }

    private Es.MethodDefinition LowerConstructor(ConstructorDeclaration ctor, bool derived)
    {
        var props = ctor.Parameters.Where(p => p.IsParameterProperty && p.Name is Identifier).ToList();
        var body = new List<Es.Node>();
        void Assigns()
        {
            foreach (var p in props)
            {
                var n = ((Identifier)p.Name).Name;
                var target = F.MemberExpression(F.ThisExpression(Sp(p)), F.Identifier(n, Sp(p.Name)), false, false, Sp(p));
                body.Add(F.ExpressionStatement(F.AssignmentExpression(Es.AssignOp.Assign, target, F.Identifier(n, Sp(p.Name)), Sp(p)), null, Sp(p)));
            }
        }

        bool inserted = props.Count == 0;
        if (!derived && !inserted)
        {
            Assigns();
            inserted = true;
        }

        foreach (var s in ctor.Body!.Statements)
        {
            LowerStatement(s, body, topLevel: false);
            if (!inserted && s is ExpressionStatement { Expression: CallExpression { Callee: SuperExpression } })
            {
                Assigns();
                inserted = true;
            }
        }

        if (!inserted)
        {
            Assigns();
        }

        var fn = F.Function(null, LowerParams(ctor.Parameters), F.BlockStatement(body, Sp(ctor.Body)), false, false, false, Sp(ctor), false, _m.SignatureOf(ctor));
        return F.MethodDefinition(Es.ClassMemberKind.Constructor, F.Identifier("constructor", Sp(ctor)), false, false, fn, Sp(ctor));
    }

    private void LowerProperty(PropertyDeclaration pd, IClassLike c, List<Es.Node> into)
    {
        if ((pd.Modifiers & (Modifiers.Declare | Modifiers.Abstract)) != 0)
        {
            return;
        }

        var span = Sp(pd);
        var symbol = FieldSymbol(c, pd);
        if (_instrumentation?.HostStoredFields is { } hasDefault && !pd.IsStatic && !pd.IsAccessor && pd.Name is Identifier or LiteralExpression { Kind: LiteralKind.String })
        {
            // the host exposes this field, so it is not an own data property; its initializer becomes the default the init method hands over
            string fname = pd.Name is Identifier fid ? fid.Name : ((LiteralExpression)pd.Name).Value;
            if (pd.Initializer is not null && TypeScriptFaults.AskHasDefault(hasDefault, symbol, pd.Initializer))
            {
                _activationThis = true;
                try
                {
                    _fieldInits.Add((fname, Lower(pd.Initializer)));
                }
                finally
                {
                    _activationThis = false;
                }
            }

            return;
        }
        if (pd.IsAccessor)
        {
            // `accessor x = v` -> a private slot plus get/set on the public name.
            string slot = LoweringHooks.AccessorSlot + (pd.Name is Identifier i ? i.Name : pd.Name is PrivateIdentifier pi ? "p_" + pi.Name : "k" + into.Count);
            into.Add(F.PropertyDefinition(F.PrivateIdentifier(slot, span), false, pd.IsStatic, pd.Initializer is null ? null : Lower(pd.Initializer), span));
            Es.Expression Slot() => F.MemberExpression(F.ThisExpression(span), F.PrivateIdentifier(slot, span), false, false, span);
            var (k1, c1) = PropKey(pd.Name);
            var getter = F.Function(null, [], F.BlockStatement([F.ReturnStatement(Slot(), span)], span), false, false, false, span, false, symbol);
            into.Add(F.MethodDefinition(Es.ClassMemberKind.Get, k1, c1, pd.IsStatic, getter, span));
            var (k2, c2) = PropKey(pd.Name);
            var setter = F.Function(null, [F.Identifier(LoweringHooks.SetterValue, span)], F.BlockStatement([F.ExpressionStatement(F.AssignmentExpression(Es.AssignOp.Assign, Slot(), F.Identifier(LoweringHooks.SetterValue, span), span), null, span)], span), false, false, false, span, false, symbol);
            into.Add(F.MethodDefinition(Es.ClassMemberKind.Set, k2, c2, pd.IsStatic, setter, span));
            return;
        }

        var (k, comp) = PropKey(pd.Name);
        Es.Expression? init = pd.Initializer is null ? null : Lower(pd.Initializer);
        if (!pd.IsStatic && RuntimeDecorators(pd.Decorators).Any() && pd.Name is Identifier or LiteralExpression { Kind: LiteralKind.String })
        {
            // a field decorator may return an initializer that maps the field's value (Stage-3): route the value through the registry
            string key = pd.Name is Identifier fi ? fi.Name : ((LiteralExpression)pd.Name).Value;
            init = F.CallExpression(F.Identifier(LoweringHooks.DecoratedFieldName, span), [F.ThisExpression(span), F.StringLiteral(key, span), init ?? F.UnaryExpression(Es.UnaryOp.Void, F.NumberLiteral(0, span), span)], false, span);
        }

        into.Add(F.PropertyDefinition(k, comp, pd.IsStatic, init, span, symbol));
    }

    // ---------- instrumented classes ----------

    // With activations every instance method, setter and arrow runs between Enter and Leave; `await` and `yield` suspend and resume the
    // activation, and catch/finally blocks re-enter it, because a rejected await continues there without passing Resume.
    private ClassInstrumentation? _instrumentation;
    private List<(string Name, Es.Expression Init)> _fieldInits = [];
    private bool _activationThis;
    private bool _frame;
    private bool _asyncGen;   // the framed function is an async generator: its `yield*` delegates to async iterators

    private const string FrameVar = LoweringHooks.Frame;
    private const string CaughtVar = LoweringHooks.Caught;

    private static string? PublicName(MethodDeclaration method) => (method.Modifiers & (Modifiers.Private | Modifiers.Protected)) != 0
        ? null
        : method.Name switch { Identifier id => id.Name, LiteralExpression literal => literal.Value, _ => null };

    // inside an activation every returned value passes through the host, which hands it back
    private static Es.CallExpression Returned(Es.Expression? value, Span span) =>
        Rt(LoweringHooks.ReturnName, span, F.Identifier(FrameVar, span), value ?? F.UnaryExpression(Es.UnaryOp.Void, F.NumberLiteral(0, span), span));

    private static Es.CallExpression Rt(string name, Span span, params Es.Node[] args) => F.CallExpression(F.Identifier(name, span), args, false, span);

    /// <summary>Body of an instance method or setter of a tracked class, wrapped in an activation; any other body lowers unchanged.</summary>
    private Es.BlockStatement InstanceBody(Block body, bool isStatic, bool framed, bool asyncGen = false, string? method = null)
    {
        if (_instrumentation is not { TracksActivations: true } || isStatic)
        {
            return LowerBlock(body);
        }

        var saved = (_activationThis, _frame, _asyncGen);
        _activationThis = true;
        _frame = framed;
        _asyncGen = asyncGen;
        try
        {
            return framed ? Framed(LowerList(body.Statements), Sp(body), method) : LowerBlock(body);
        }
        finally
        {
            (_activationThis, _frame, _asyncGen) = saved;
        }
    }

    private static Es.BlockStatement Framed(List<Es.Node> statements, Span span, string? method = null)
    {
        var enter = F.VariableDeclaration(Es.VarKind.Const, [F.VariableDeclarator(F.Identifier(FrameVar, span), method is null
            ? Rt(LoweringHooks.EnterName, span, F.ThisExpression(span))
            : Rt(LoweringHooks.EnterName, span, F.ThisExpression(span), F.StringLiteral(method, span)), span)], span);
        var leave = F.BlockStatement([F.ExpressionStatement(Rt(LoweringHooks.LeaveName, span, F.Identifier(FrameVar, span)), null, span)], span);

        // an observed method reports an error that gets past its own handlers, and rethrows it untouched
        var failed = method is null ? null : F.CatchClause(F.Identifier(CaughtVar, span), F.BlockStatement([
            F.ExpressionStatement(Rt(LoweringHooks.ThrowName, span, F.Identifier(FrameVar, span)), null, span),
            F.ThrowStatement(F.Identifier(CaughtVar, span), span),
        ], span), span);
        return F.BlockStatement([enter, F.TryStatement(F.BlockStatement(statements, span), failed, leave, span)], span);
    }

    private static Es.ExpressionStatement ReenterStatement(Span span) => F.ExpressionStatement(Rt(LoweringHooks.ReenterName, span, F.Identifier(FrameVar, span)), null, span);

    private static Es.MethodDefinition FieldInitMethod(List<(string Name, Es.Expression Init)> inits, Span span)
    {
        var body = new List<Es.Node>();
        foreach (var (name, init) in inits)
        {
            var thunk = F.Function(null, [], init, false, false, true, span, false, null);
            body.Add(F.ExpressionStatement(Rt(LoweringHooks.FieldInitName, span, F.ThisExpression(span), F.StringLiteral(name, span), thunk), null, span));
        }

        var fn = F.Function(null, [], F.BlockStatement(body, span), false, false, false, span, false, null);
        return F.MethodDefinition(Es.ClassMemberKind.Method, F.StringLiteral(LoweringHooks.FieldInitMethodName, span), false, false, fn, span);
    }

    private MemberSymbol? FieldSymbol(IClassLike c, PropertyDeclaration pd)
    {
        var cls = _m.ClassOf((Node)c);
        if (cls is null)
        {
            return null;
        }

        var owner = pd.IsStatic ? cls.StaticSide : cls;
        var members = owner?.OwnMembers;
        string? name = pd.Name switch { Identifier i => i.Name, LiteralExpression l => l.Value, PrivateIdentifier p => "#" + p.Name, _ => null };
        return members?.FirstOrDefault(x => ReferenceEquals(x.Declaration, pd)) ?? (name is null ? null : members?.FirstOrDefault(x => x.Name == name));
    }

    // ---------- user decorators ----------

    /// <summary>
    /// <c>__tsDecorate(class C {...}, [classDecorators], [[kind, key, isStatic, isPrivate, [decorators]], ...])</c>. The executor's host function applies
    /// them (member decorators bottom-to-top, then class decorators) and returns the class to bind.
    /// </summary>
    private Es.CallExpression DecorateCall(Es.ClassNode cls, IClassLike c, Node node)
    {
        var span = Sp(node);
        var classDecs = RuntimeDecorators(c.Decorators).Select(d => (Es.Node)Lower(d.Expression)).ToList();
        var specs = new List<Es.Node>();
        foreach (var m in c.Members)
        {
            if (m is not MemberNode { Decorators.Count: > 0 } mn)
            {
                continue;
            }

            var decs = RuntimeDecorators(mn.Decorators).Select(d => (Es.Node)Lower(d.Expression)).ToList();
            if (decs.Count == 0)
            {
                continue;
            }

            (string kind, Node? nameNode) = m switch
            {
                MethodDeclaration md => ("method", md.Name),
                AccessorDeclaration ad => (ad.IsGetter ? "getter" : "setter", ad.Name),
                PropertyDeclaration pd => (pd.IsAccessor ? "accessor" : "field", pd.Name),
                _ => ("", null),
            };
            if (nameNode is null)
            {
                continue;
            }

            Es.Node key = nameNode switch
            {
                Identifier i => F.StringLiteral(i.Name, span),
                LiteralExpression l => F.StringLiteral(l.Value, span),
                PrivateIdentifier p => F.StringLiteral("#" + p.Name, span),
                ComputedPropertyName cp => Lower(cp.Expression),
                _ => throw Cannot("decorated member key", nameNode),
            };
            specs.Add(F.ArrayLiteral([F.StringLiteral(kind, span), key, F.BooleanLiteral(mn.IsStatic, span), F.BooleanLiteral(nameNode is PrivateIdentifier, span), F.ArrayLiteral(decs, span)], span));
        }

        return F.CallExpression(F.Identifier(LoweringHooks.DecorateName, span), [cls, F.ArrayLiteral(classDecs, span), F.ArrayLiteral(specs, span)], false, span);
    }
}
