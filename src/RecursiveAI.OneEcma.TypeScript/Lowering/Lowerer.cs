using System.Numerics;
using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;
using Es = RecursiveAI.OneEcma.Syntax;
using F = RecursiveAI.OneEcma.Syntax.SyntaxFactory;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>Statements, declarations and modules. Expressions, classes and patterns are in the other partials.</summary>
internal sealed partial class Lowerer
{
    private readonly CheckedModule _m;
    private readonly bool _cell;
    private readonly IModuleSources? _modules;
    private readonly SourceFileNode _file;
    private IReadOnlyDictionary<Node, TypeSymbol> Types => _m.ExprTypes;

    private readonly CallSiteResolver? _sites;
    private readonly TypeScriptExtension _extension;
    private readonly LoweringOptions _options;

    public Lowerer(CheckedModule module, bool isCell, LoweringOptions options)
    {
        _options = options;
        _sites = isCell ? options.CallSites : null;
        _m = module;
        _cell = isCell;
        _modules = HostModuleSources.Of(options.Modules);
        _file = module.File;
        _extension = module.Checker.Session.Universe.Extension;
    }

    /// <summary>The statement, expression or pattern lowering last went into.</summary>
    public SourceSpan Reached { get; private set; }

    private void Descend(Node n)
    {
        Reached = n.Span;
        DeepSource.Check();
    }

    private static LoweringException Cannot(string what, Node at) => new(TypeScriptDiagnosticCodes.CannotLower, what, at.Span);

    private static Span Sp(Node n) => new(n.Span.Start, n.Span.End);

    private static Span Sp(SourceSpan s) => new(s.Start, s.End);

    public Es.Program LowerProgram()
    {
        var body = new List<Es.Node>();
        if (_cell)
        {
            // Cells are strict like ES modules; top-level `await` and global declarations come from the engine's cell mode.
            body.Add(F.ExpressionStatement(F.StringLiteral("use strict", default), "use strict", default));

            // or a cell of declarations would complete with the directive's own string
            body.Add(F.ExpressionStatement(F.UnaryExpression(Es.UnaryOp.Void, F.NumberLiteral(0, default), default), null, default));
        }

        PlanNamespaces(_file.Statements);
        foreach (var s in _file.Statements)
        {
            LowerStatement(s, body, topLevel: true);
        }

        return F.Program(body, isModule: !_cell, new Span(0, _file.File.Text.Length));
    }

    // ---------- statements ----------

    private static bool IsErased(Statement s) => s switch
    {
        InterfaceDeclaration or TypeAliasDeclaration or NamespaceExportDeclaration or EmptyStatement => true,
        NamespaceDeclaration n => !Runs(n),
        Declaration d when d.IsAmbient => true,
        FunctionDeclaration { Body: null } => true,
        _ => false,
    };

    private void LowerStatement(Statement s, List<Es.Node> into, bool topLevel)
    {
        Descend(s);
        if (IsErased(s) || (s is ImportAliasDeclaration alias && !KeepsAlias(alias)))
        {
            return;
        }

        switch (s)
        {
            case NamespaceDeclaration ns:
                LowerNamespace(ns, into, topLevel);
                return;
            case ImportAliasDeclaration ia:
                LowerImportAlias(ia, into, topLevel);
                return;
            case ExportAssignment xa:
                // the module's default export stands for the assigned value; a cell has no exports
                into.Add(_cell ? F.ExpressionStatement(Lower(xa.Expression), null, Sp(xa)) : F.ExportDefaultDeclaration(Lower(xa.Expression), Sp(xa)));
                return;
            case VariableStatement exported when exported.IsExported && _namespace is not null:
                LowerNamespaceVariables(exported, into);
                return;
            case VariableStatement vs:
                {
                    var decl = LowerVarList(vs.List, hoistToGlobal: _cell && topLevel);
                    into.Add(Exported(decl, vs, Sp(vs)));
                    return;
                }

            case FunctionDeclaration fd:
                {
                    var fn = LowerFunctionDecl(fd);
                    if (fd.IsExported && !_cell && (fd.Modifiers & Modifiers.Default) != 0)
                    {
                        into.Add(F.ExportDefaultDeclaration(F.FunctionDeclaration(fn, Sp(fd)), Sp(fd)));
                    }
                    else
                    {
                        into.Add(Exported(F.FunctionDeclaration(fn, Sp(fd)), fd, Sp(fd)));
                    }

                    return;
                }

            case ClassDeclaration cd:
                LowerClassDeclaration(cd, into, topLevel);
                return;
            case EnumDeclaration ed:
                {
                    if (!_mergedEnums.Contains(ed))
                    {
                        into.Add(Exported(LowerEnum(ed), ed, Sp(ed)));
                        return;
                    }

                    if (_declaring.Contains(ed))
                    {
                        DeclareShared(ed, ed.Name, into, topLevel);
                    }

                    // the variable exists already: add the members to the object the namespace shares
                    var whole = LowerEnum(ed).Declarations[0];
                    into.Add(F.ExpressionStatement(F.AssignmentExpression(Es.AssignOp.Assign, F.Identifier(ed.Name.Name, Sp(ed.Name)), whole.Init!, Sp(ed)), null, Sp(ed)));
                    return;
                }

            case ImportDeclaration imp:
                LowerImport(imp, into);
                return;
            case ExportNamedDeclaration en:
                LowerExportNamed(en, into);
                return;
            case ExportAllDeclaration ea:
                if (!ea.IsTypeOnly && !_cell)
                {
                    into.Add(F.ExportAllDeclaration(ea.Alias is null ? null : ModuleName(ea.Alias), F.StringLiteral(ResolveSpecifier(ea.Source), Sp(ea)), [], Sp(ea)));
                }

                return;
            case ExportDefaultExpression ex:
                into.Add(_cell ? F.ExpressionStatement(Lower(ex.Expression), null, Sp(ex)) : F.ExportDefaultDeclaration(Lower(ex.Expression), Sp(ex)));
                return;
            case ExpressionStatement es:
                into.Add(F.ExpressionStatement(Lower(es.Expression), null, Sp(es)));
                return;
            case Block b:
                into.Add(LowerBlock(b));
                return;
            case IfStatement ifs:
                into.Add(F.IfStatement(Lower(ifs.Test), Body(ifs.Consequent), ifs.Alternate is null ? null : Body(ifs.Alternate), Sp(ifs)));
                return;
            case ForStatement fs:
                into.Add(F.ForStatement(
                    fs.Init switch { VariableDeclarationList l => LowerVarList(l, false), Expression e => Lower(e), _ => null },
                    fs.Test is null ? null : Lower(fs.Test),
                    fs.Update is null ? null : Lower(fs.Update),
                    Body(fs.Body),
                    Sp(fs)));
                return;
            case ForInStatement fi:
                into.Add(F.ForInStatement(ForLeft(fi.Left), Lower(fi.Right), Body(fi.Body), Sp(fi)));
                return;
            case ForOfStatement fo:
                if (fo.IsAwait && _frame)
                {
                    // each step of a `for await` suspends on the iterator: the wrapper suspends before it, the body and the code after the loop re-enter
                    var fsp = Sp(fo);
                    var iter = Rt(LoweringHooks.IterateName, fsp, F.Identifier(FrameVar, fsp), Lower(fo.Right), F.BooleanLiteral(true, fsp));
                    into.Add(F.ForOfStatement(ForLeft(fo.Left), iter, F.BlockStatement([ReenterStatement(fsp), Body(fo.Body)], fsp), true, fsp));
                    into.Add(ReenterStatement(fsp));
                    return;
                }

                into.Add(F.ForOfStatement(ForLeft(fo.Left), Lower(fo.Right), Body(fo.Body), fo.IsAwait, Sp(fo)));
                return;
            case WhileStatement ws:
                into.Add(F.WhileStatement(Lower(ws.Test), Body(ws.Body), Sp(ws)));
                return;
            case DoWhileStatement dw:
                into.Add(F.DoWhileStatement(Body(dw.Body), Lower(dw.Test), Sp(dw)));
                return;
            case ReturnStatement rs:
                var returned = rs.Argument is null ? null : Lower(rs.Argument);
                into.Add(F.ReturnStatement(_frame ? Returned(returned, Sp(rs)) : returned, Sp(rs)));
                return;
            case BreakStatement bs:
                into.Add(F.BreakStatement(bs.Label is null ? null : F.Identifier(bs.Label.Name, Sp(bs.Label)), Sp(bs)));
                return;
            case ContinueStatement cs:
                into.Add(F.ContinueStatement(cs.Label is null ? null : F.Identifier(cs.Label.Name, Sp(cs.Label)), Sp(cs)));
                return;
            case ThrowStatement ts:
                into.Add(F.ThrowStatement(Lower(ts.Argument), Sp(ts)));
                return;
            case TryStatement tr:
                into.Add(F.TryStatement(
                    LowerBlock(tr.Block),
                    tr.Handler is null ? null : F.CatchClause(tr.Handler.Param is null ? null : BindingTarget(tr.Handler.Param), WithReenter(LowerBlock(tr.Handler.Body)), Sp(tr.Handler)),
                    tr.Finalizer is null ? null : WithReenter(LowerBlock(tr.Finalizer)),
                    Sp(tr)));
                return;
            case SwitchStatement sw:
                into.Add(F.SwitchStatement(Lower(sw.Discriminant), sw.Cases.Select(c => F.SwitchCase(c.Test is null ? null : Lower(c.Test), LowerList(c.Consequent), Sp(c))).ToList(), Sp(sw)));
                return;
            case LabeledStatement ls:
                into.Add(F.LabeledStatement(F.Identifier(ls.Label.Name, Sp(ls.Label)), Body(ls.Body), Sp(ls)));
                return;
            case DebuggerStatement:
                into.Add(F.DebuggerStatement(Sp(s)));
                return;
            case WithStatement wi:
                into.Add(F.WithStatement(Lower(wi.Object), Body(wi.Body), Sp(wi)));
                return;
        }

        throw Cannot($"cannot lower statement {s.GetType().Name}", s);
    }

    /// <summary>In a write frame, a catch/finally block starts by re-entering it: a rejected await resumes straight into the handler.</summary>
    private Es.BlockStatement WithReenter(Es.BlockStatement block) =>
        _frame ? F.BlockStatement([ReenterStatement(block.Span), .. block.Body], block.Span) : block;

    private List<Es.Node> LowerList(IEnumerable<Statement> statements)
    {
        var list = new List<Es.Node>();
        if (statements is IReadOnlyList<Statement> own)
        {
            PlanNamespaces(own);
        }

        foreach (var s in statements)
        {
            LowerStatement(s, list, topLevel: false);
        }

        return list;
    }

    private Es.BlockStatement LowerBlock(Block b) => F.BlockStatement(LowerList(b.Statements), Sp(b));

    /// <summary>A statement in a body position (if/for/while): a single node, a block when it lowered to several or none.</summary>
    private Es.Node Body(Statement s)
    {
        var list = LowerList([s]);
        return list.Count == 1 ? list[0] : F.BlockStatement(list, Sp(s));
    }

    private Es.Node ForLeft(Node left) => left switch
    {
        VariableDeclarationList l => LowerVarList(l, false),
        Expression e => AssignTarget(e),
        _ => throw Cannot("cannot lower for-loop head", left),
    };

    /// <summary>
    /// Wraps a declaration in an <c>export</c> when the TS declaration is exported (modules only; a cell has no export surface).
    /// </summary>
    private Es.Node Exported(Es.Node declaration, Declaration d, Span span) =>
        d.IsExported && !_cell && _namespace is null ? F.ExportNamedDeclaration(declaration, [], null, [], span) : declaration;

    private Es.VariableDeclaration LowerVarList(VariableDeclarationList l, bool hoistToGlobal)
    {
        // Top-level let/const/class of a cell become `var`: a later cell (or a retry after a failed one) may declare the same name again,
        // which a global lexical binding forbids. The checker still enforces const-ness.
        var kind = l.Kind switch
        {
            VariableKind.Using => Es.VarKind.Using,
            VariableKind.AwaitUsing => Es.VarKind.AwaitUsing,
            _ when hoistToGlobal => Es.VarKind.Var,
            VariableKind.Var => Es.VarKind.Var,
            VariableKind.Let => Es.VarKind.Let,
            _ => Es.VarKind.Const,
        };
        var decls = new List<Es.VariableDeclarator>();
        foreach (var d in l.Declarations)
        {
            Es.Expression? init = d.Initializer is null ? null : GuardDestructure(d.Name, d.Initializer, Lower(d.Initializer));
            if (init is null && hoistToGlobal && l.Kind != VariableKind.Var)
            {
                init = F.UnaryExpression(Es.UnaryOp.Void, F.NumberLiteral(0, Sp(d)), Sp(d));
            }

            decls.Add(F.VariableDeclarator(BindingTarget(d.Name), init, Sp(d)));
        }

        return F.VariableDeclaration(kind, decls, Sp(l));
    }

    // ---------- functions ----------

    private List<Es.Node> LowerParams(IReadOnlyList<Parameter> ps)
    {
        var list = new List<Es.Node>();
        foreach (var p in ps)
        {
            if (p.Name is Identifier { Name: "this" })
            {
                continue;
            }

            Es.Node target = BindingTarget(p.Name);
            if (p.Initializer is not null)
            {
                target = F.AssignmentPattern(target, Lower(p.Initializer), Sp(p));
            }

            list.Add(p.IsRest ? F.RestElement(target, Sp(p)) : target);
        }

        return list;
    }

    private Es.FunctionNode LowerFunctionDecl(FunctionDeclaration fd) => Isolated(() =>
        F.Function(fd.Name is null ? null : F.Identifier(fd.Name.Name, Sp(fd.Name)), LowerParams(fd.Parameters), LowerBlock(fd.Body!), fd.IsAsync, fd.IsGenerator, false, Sp(fd), false, _m.SignatureOf(fd)));

    // ---------- enums ----------

    private string? _enumName;
    private HashSet<string>? _enumMembers;

    private static string EnumKey(Node n) => n switch { Identifier i => i.Name, LiteralExpression l => l.Value, _ => "" };

    /// <summary>
    /// <c>var E = (function (E) { E[E["A"] = 0] = "A"; ... return E; })({});</c> as a tree. String-valued members have no reverse mapping;
    /// numeric constants fold, anything else evaluates at run time (const enums are regular enums, like the browser printer).
    /// </summary>
    private Es.VariableDeclaration LowerEnum(EnumDeclaration ed)
    {
        var span = Sp(ed);
        string name = ed.Name.Name;
        var body = new List<Es.Node>();
        var consts = new Dictionary<string, object>();
        var saveName = _enumName;
        var saveMembers = _enumMembers;
        _enumName = name;
        _enumMembers = [.. _enumParts.TryGetValue(ed, out var every) ? every : ed.Members.Select(m => EnumKey(m.Name))];
        object? prev = null;
        bool prevKnown = true;
        string? prevName = null;
        Es.Expression E() => F.Identifier(name, span);
        Es.Expression Key(string k) => F.StringLiteral(k, span);
        Es.Expression Member(string k) => F.MemberExpression(E(), Key(k), true, false, span);
        foreach (var m in ed.Members)
        {
            string key = EnumKey(m.Name);
            object? value = m.Initializer is not null ? ConstEval(m.Initializer, consts) : prevName is null ? 0.0 : prevKnown && prev is double pd ? pd + 1 : null;
            Es.Expression assign;
            if (value is string sv)
            {
                assign = F.AssignmentExpression(Es.AssignOp.Assign, Member(key), F.StringLiteral(sv, Sp(m)), Sp(m));
            }
            else
            {
                Es.Expression num = value is double dv
                    ? Number(dv, Sp(m))
                    : m.Initializer is not null
                        ? Lower(m.Initializer)
                        : F.BinaryExpression(Es.BinaryOp.Add, Member(prevName!), F.NumberLiteral(1, Sp(m)), Sp(m));
                var inner = F.AssignmentExpression(Es.AssignOp.Assign, Member(key), num, Sp(m));
                assign = F.AssignmentExpression(Es.AssignOp.Assign, F.MemberExpression(E(), inner, true, false, Sp(m)), Key(key), Sp(m));
            }

            body.Add(F.ExpressionStatement(assign, null, Sp(m)));
            if (value is not null)
            {
                consts[key] = value;
            }

            prev = value;
            prevKnown = value is not null;
            prevName = key;
        }

        _enumName = saveName;
        _enumMembers = saveMembers;
        body.Add(F.ReturnStatement(E(), span));
        var fn = F.Function(null, [F.Identifier(name, span)], F.BlockStatement(body, span), false, false, false, span, parenthesized: true, hostData: _m.EnumOf(ed));
        var call = F.CallExpression(fn, [_mergedEnums.Contains(ed) ? SharedObject(name, span) : F.ObjectLiteral([], span)], false, span);
        return F.VariableDeclaration(_cell ? Es.VarKind.Var : Es.VarKind.Const, [F.VariableDeclarator(F.Identifier(name, Sp(ed.Name)), call, span)], span);
    }

    /// <summary>A number as source could write it: a literal is never negative, and infinity and NaN are divisions, so no name in scope can stand in for them.</summary>
    private static Es.Expression Number(double value, Span span) =>
        double.IsNaN(value) ? F.BinaryExpression(Es.BinaryOp.Divide, F.NumberLiteral(0, span), F.NumberLiteral(0, span), span)
        : double.IsNegative(value) ? F.UnaryExpression(Es.UnaryOp.Minus, Number(-value, span), span)
        : double.IsPositiveInfinity(value) ? F.BinaryExpression(Es.BinaryOp.Divide, F.NumberLiteral(1, span), F.NumberLiteral(0, span), span)
        : F.NumberLiteral(value, span);

    private static object? ConstEval(Expression e, Dictionary<string, object> consts)
    {
        DeepSource.Check();
        switch (e)
        {
            case LiteralExpression { Kind: LiteralKind.Number } n:
                return n.Number;
            case LiteralExpression { Kind: LiteralKind.String } s:
                return s.Value;
            case ParenthesizedExpression p:
                return ConstEval(p.Expression, consts);
            case TemplateExpression t:
                {
                    var text = new System.Text.StringBuilder(t.Quasis[0].Cooked);
                    for (int i = 0; i < t.Expressions.Count; i++)
                    {
                        if (ConstEval(t.Expressions[i], consts) is not string part)
                        {
                            return null;
                        }

                        text.Append(part).Append(t.Quasis[i + 1].Cooked);
                    }

                    return text.ToString();
                }
            case Identifier id when consts.TryGetValue(id.Name, out var v):
                return v;
            case MemberExpression { Property: Identifier pn } when consts.TryGetValue(pn.Name, out var v2):
                return v2;
            case UnaryExpression u when ConstEval(u.Operand, consts) is double d:
                return u.Operator switch { "-" => -d, "+" => d, "~" => (double)~(int)d, _ => null };
            case BinaryExpression b:
                {
                    object? l = ConstEval(b.Left, consts), r = ConstEval(b.Right, consts);
                    if (l is string ls && r is string rs && b.Operator == "+")
                    {
                        return ls + rs;
                    }

                    if (l is double x && r is double y)
                    {
                        return b.Operator switch
                        {
                            "+" => x + y,
                            "-" => x - y,
                            "*" => x * y,
                            "/" => x / y,
                            "%" => x % y,
                            "**" => Math.Pow(x, y),
                            "<<" => (double)((int)x << (int)y),
                            ">>" => (double)((int)x >> (int)y),
                            ">>>" => (double)((uint)(int)x >> (int)y),
                            "&" => (double)((int)x & (int)y),
                            "|" => (double)((int)x | (int)y),
                            "^" => (double)((int)x ^ (int)y),
                            _ => null,
                        };
                    }

                    return null;
                }
        }

        return null;
    }

    // ---------- modules ----------

    private string ResolveSpecifier(string specifier) =>
        _modules is not null && _modules.TryResolve(_m.Path, specifier, out var resolved) ? resolved : specifier;

    private static Es.Node ModuleName(Node n) => n switch
    {
        Identifier i => F.Identifier(i.Name, Sp(i)),
        LiteralExpression l => F.StringLiteral(l.Value, Sp(l)),
        _ => throw Cannot("bad module export name", n),
    };

    private bool IsOnlyAType(string specifier, string name) =>
        _m.Checker.Session.LoadFrom(_m.Path, specifier)?.ResolveExport(name) is { HasValueFacet: false };

    private void LowerImport(ImportDeclaration imp, List<Es.Node> into)
    {
        if (imp.IsTypeOnly)
        {
            return;
        }

        bool sideEffectOnly = imp.DefaultName is null && imp.NamespaceName is null && !imp.HasNamedClause;
        var def = imp.DefaultName is not null && _file.ValueReferences.Contains(imp.DefaultName.Name) ? imp.DefaultName : null;
        var ns = imp.NamespaceName is not null && _file.ValueReferences.Contains(imp.NamespaceName.Name) ? imp.NamespaceName : null;
        // an interface or alias imported without `type` and passed on has nothing to import at run time
        var named = imp.Named.Where(s => !s.IsTypeOnly && _file.ValueReferences.Contains(s.Local.Name)
            && !IsOnlyAType(imp.Source, s.ImportedName is LiteralExpression l ? l.Value : s.Imported!.Name)).ToList();
        if (!sideEffectOnly && def is null && ns is null && named.Count == 0)
        {
            return;
        }

        string source = ResolveSpecifier(imp.Source);
        var span = Sp(imp);
        if (_m.UsesExportAssignment(imp.Source))
        {
            // the module's default export stands for the assigned value: `* as ns` is that value and named imports are its properties
            var assigned = def ?? ns;
            def = assigned;
            ns = null;
            if (!_cell && named.Count > 0)
            {
                var holder = def is null ? LoweringHooks.ImportedDefault + imp.Span.Start : def.Name;
                into.Add(F.ImportDeclaration([F.ImportSpecifier(Es.ImportSpecifierKind.Default, null, F.Identifier(holder, span), span)], F.StringLiteral(source, span), [], span));
                var picked = named.Select(n =>
                {
                    string imported = n.ImportedName is LiteralExpression l ? l.Value : n.Imported!.Name;
                    return F.Property(Es.PropertyKind.Init, F.StringLiteral(imported, Sp(n)), false, F.Identifier(n.Local.Name, Sp(n.Local)), false, Sp(n));
                });
                into.Add(F.VariableDeclaration(Es.VarKind.Const, [F.VariableDeclarator(F.ObjectPattern(picked, span), F.Identifier(holder, span), span)], span));
                return;
            }
        }
        if (_cell)
        {
            // A cell has no static imports: `import {a} from "m"` is `var {a} = await import("m")` (the cell is an async body).
            Es.Expression load() => F.AwaitExpression(F.ImportCall(F.StringLiteral(source, span), null, span), span);
            if (sideEffectOnly)
            {
                into.Add(F.ExpressionStatement(load(), null, span));
                return;
            }

            if (ns is not null && def is null && named.Count == 0)
            {
                into.Add(F.VariableDeclaration(Es.VarKind.Var, [F.VariableDeclarator(F.Identifier(ns.Name, Sp(ns)), load(), span)], span));
                return;
            }

            var props = new List<Es.Node>();
            if (def is not null)
            {
                props.Add(F.Property(Es.PropertyKind.Init, F.Identifier("default", Sp(def)), false, F.Identifier(def.Name, Sp(def)), false, Sp(def)));
            }

            foreach (var n in named)
            {
                string imported = n.ImportedName is LiteralExpression l ? l.Value : n.Imported!.Name;
                bool same = imported == n.Local.Name && n.ImportedName is not LiteralExpression;
                Es.Node key = n.ImportedName is LiteralExpression ? F.StringLiteral(imported, Sp(n)) : F.Identifier(imported, Sp(n));
                props.Add(F.Property(Es.PropertyKind.Init, key, false, F.Identifier(n.Local.Name, Sp(n.Local)), same, Sp(n)));
            }

            var decls = new List<Es.VariableDeclarator> { F.VariableDeclarator(F.ObjectPattern(props, span), load(), span) };
            if (ns is not null)
            {
                decls[0] = F.VariableDeclarator(F.Identifier(LoweringHooks.ImportedNamespace + ns.Name, span), load(), span);
                decls.Add(F.VariableDeclarator(F.Identifier(ns.Name, span), F.Identifier(LoweringHooks.ImportedNamespace + ns.Name, span), span));
                decls.Add(F.VariableDeclarator(F.ObjectPattern(props, span), F.Identifier(LoweringHooks.ImportedNamespace + ns.Name, span), span));
            }

            into.Add(F.VariableDeclaration(Es.VarKind.Var, decls, span));
            return;
        }

        var specs = new List<Es.ImportSpecifier>();
        if (def is not null)
        {
            specs.Add(F.ImportSpecifier(Es.ImportSpecifierKind.Default, null, F.Identifier(def.Name, Sp(def)), Sp(def)));
        }

        if (ns is not null)
        {
            specs.Add(F.ImportSpecifier(Es.ImportSpecifierKind.Namespace, null, F.Identifier(ns.Name, Sp(ns)), Sp(ns)));
        }

        foreach (var n in named)
        {
            Es.Node imported = n.ImportedName is LiteralExpression l ? F.StringLiteral(l.Value, Sp(l)) : F.Identifier(n.Imported!.Name, Sp(n.Imported));
            specs.Add(F.ImportSpecifier(Es.ImportSpecifierKind.Named, imported, F.Identifier(n.Local.Name, Sp(n.Local)), Sp(n)));
        }

        into.Add(F.ImportDeclaration(specs, F.StringLiteral(source, span), [], span));
    }

    private void LowerExportNamed(ExportNamedDeclaration en, List<Es.Node> into)
    {
        if (en.IsTypeOnly || _cell)
        {
            return;
        }

        var specs = new List<Es.ExportSpecifier>();
        foreach (var s in en.Specifiers)
        {
            if (s.IsTypeOnly)
            {
                continue;
            }

            if (en.Source is { } from && s.Local is Identifier re && IsOnlyAType(from, re.Name))
            {
                continue;
            }

            // `export { T }` of an interface or alias has no runtime binding; a re-export of a name the target only has as a type is dropped above.
            if (en.Source is null && s.Local is Identifier li && _m.ValueType(li.Name) is null)
            {
                continue;
            }

            specs.Add(F.ExportSpecifier(ModuleName(s.Local), ModuleName(s.Exported ?? s.Local), Sp(s)));
        }

        if (specs.Count == 0 && en.Specifiers.Count > 0)
        {
            return;
        }

        into.Add(F.ExportNamedDeclaration(null, specs, en.Source is null ? null : F.StringLiteral(ResolveSpecifier(en.Source), Sp(en)), [], Sp(en)));
    }
}
