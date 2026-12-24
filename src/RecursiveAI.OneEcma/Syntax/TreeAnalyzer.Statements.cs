using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

internal sealed partial class TreeAnalyzer
{
    private Node VisitStmt(Node n, StmtCtx ctx, bool prologue = false)
    {
        Enter(n);
        try
        {
            return VisitStmtCore(n, ctx, prologue);
        }
        finally
        {
            Leave();
        }
    }

    private Node VisitStmtCore(Node n, StmtCtx ctx, bool prologue)
    {
        switch (n)
        {
            case ExpressionStatement es:
                return VisitExpressionStatement(es, prologue);
            case VariableDeclaration vd:
                return VisitVariableStatement(vd, ctx);
            case FunctionDeclaration fd:
                return VisitFunctionDeclaration(fd, ctx);
            case ClassDeclaration cd:
                if (ctx != StmtCtx.List)
                {
                    Report("unexpected-token", UnexpectedTokenMessage("class"), cd.Start, cd.Start + 5);
                }

                return VisitClassDeclaration(cd);
            case BlockStatement b:
                return VisitBlock(b);
            case EmptyStatement or DebuggerStatement:
                return n;
            case IfStatement ifs:
                {
                    Expression test = VisitExpr(ifs.Test);
                    Node cons = VisitStmt(ifs.Consequent, StmtCtx.IfBody);
                    Node? alt = ifs.Alternate is null ? null : VisitStmt(ifs.Alternate, StmtCtx.IfBody);
                    return Finish(ifs, test, cons, alt);
                }

            case ForStatement fs:
                return VisitFor(fs);
            case ForInStatement fi:
                return VisitForInOf(fi, fi.Left, fi.Right, fi.Body, isOf: false, isAwait: false);
            case ForOfStatement fo:
                return VisitForInOf(fo, fo.Left, fo.Right, fo.Body, isOf: true, fo.IsAwait);
            case WhileStatement w:
                {
                    Expression test = VisitExpr(w.Test);
                    Node body = VisitLoopBody(w.Body);
                    return Finish(w, test, body);
                }

            case DoWhileStatement dw:
                {
                    Node body = VisitLoopBody(dw.Body);
                    Expression test = VisitExpr(dw.Test);
                    return Finish(dw, body, test);
                }

            case ReturnStatement r:
                {
                    if (!_fn.CanReturn)
                    {
                        Report("illegal-return", Messages.IllegalReturn, r.Start, r.Start + 6);
                    }

                    Expression? arg = r.Argument is null ? null : VisitExpr(r.Argument);
                    return Finish(r, arg);
                }

            case BreakStatement br:
                return VisitBreakContinue(br, br.Label, isBreak: true);
            case ContinueStatement co:
                return VisitBreakContinue(co, co.Label, isBreak: false);
            case ThrowStatement th:
                return Finish(th, VisitExpr(th.Argument));
            case TryStatement ts:
                return VisitTry(ts);
            case SwitchStatement sw:
                return VisitSwitch(sw);
            case LabeledStatement ls:
                return VisitLabeled(ls, ctx);
            case WithStatement ws:
                {
                    if (_strict)
                    {
                        Report("strict-with", Messages.StrictWith, ws.Start, ws.Start + 4);
                    }

                    Expression obj = VisitExpr(ws.Object);
                    ScopeRules.MarkWith(_scope);
                    Node body = VisitStmt(ws.Body, StmtCtx.Single);
                    return Finish(ws, obj, body);
                }

            case ImportDeclaration or ExportNamedDeclaration or ExportDefaultDeclaration or ExportAllDeclaration:
                return VisitModuleItem(n, ctx);
            default:
                Invalid(n, "a " + n.Kind + " cannot be used as a statement");
                return n;
        }
    }

    private ExpressionStatement VisitExpressionStatement(ExpressionStatement es, bool prologue)
    {
        if (es.Directive is { } raw)
        {
            if (!prologue || es.Expression is not StringLiteral { IsParenthesized: false } lit)
            {
                Invalid(es, "a directive is a string literal statement at the start of a program or function body");
            }
            else if (raw.IndexOf('\\', StringComparison.Ordinal) < 0 && raw != lit.Value)
            {
                Invalid(es, "the text of a directive is the text of its string literal");
            }
        }

        Expression e = VisitExpr(es.Expression);
        return Finish(es, e);
    }

    // ---- blocks and declarations -----------------------------------------------------------

    private BlockStatement VisitBlock(BlockStatement b)
    {
        Scope scope = PushScope(ScopeKind.Block, b.Start);
        var body = new List<Node>(b.Body.Count);
        foreach (Node st in b.Body)
        {
            body.Add(VisitStmt(st, StmtCtx.List));
        }

        PopScope();
        return new BlockStatement(b.Start, b.End, body, scope);
    }

    private VariableDeclaration VisitVariableStatement(VariableDeclaration vd, StmtCtx ctx)
    {
        if (ctx != StmtCtx.List)
        {
            switch (vd.DeclarationKind)
            {
                case VarKind.Const:
                    Report("unexpected-token", UnexpectedTokenMessage("const"), vd.Start, vd.Start + 5);
                    break;
                case VarKind.Let:
                    Report("lexical-in-single-statement", Messages.SingleStatementLexical, vd.Start, vd.Start + 3);
                    break;
                case VarKind.Using or VarKind.AwaitUsing:
                    ReportUsingPosition(vd, ctx);
                    break;
            }
        }
        else if (vd.DeclarationKind is VarKind.Using or VarKind.AwaitUsing && _scope.Kind is ScopeKind.Global or ScopeKind.Eval or ScopeKind.Switch)
        {
            ReportUsingPosition(vd, ctx);
        }

        return VisitVarDecl(vd, inForInOfHead: false);
    }

    /// <summary>
    /// A using declaration may not sit directly in a script, eval code, a switch case or a single-statement body (ECMA-262 14.2, 14.3.1, 16.1.1).
    /// V8 reads <c>using</c> as an identifier there, so the headline blames the name that follows it; the report explains the real rule.
    /// </summary>
    private void ReportUsingPosition(VariableDeclaration vd, StmtCtx ctx)
    {
        bool awaitUsing = vd.DeclarationKind == VarKind.AwaitUsing;
        Node culprit = vd.Declarations[0].Id;
        string name = (culprit as Identifier)?.Name ?? "";
        Diagnostic? d = Report("using-position", UnexpectedIdentifierMessage(name), culprit.Start, culprit.End);
        if (d is null)
        {
            return;
        }

        string kw = awaitUsing ? "await using" : "using";
        d.PrimaryLabel = "`" + kw + "` declarations are not allowed here";
        if (ctx != StmtCtx.List)
        {
            d.Help.Add("a `" + kw + "` declaration needs a block: write `{ " + kw + " " + name + " = ...; ... }`");
        }
        else if (_scope.Kind == ScopeKind.Switch)
        {
            d.Help.Add("put the case body in a block: `case 1: { " + kw + " " + name + " = ...; }`");
        }
        else
        {
            d.Help.Add("`" + kw + "` declarations belong in a block, a function body or a module; wrap the code in `{ ... }` or an `async function`");
        }
    }

    private static string UnexpectedTokenMessage(string text) => "Unexpected token '" + text + "'";

    /// <summary>V8's wording for an unexpected identifier token (what <c>err.message</c> says).</summary>
    private string UnexpectedIdentifierMessage(string name)
    {
        if (_strict && Keywords.IsStrictReserved(name))
        {
            return Messages.UnexpectedStrictReserved;
        }

        if (name == "await" && (_module || _fn.IsAsync))
        {
            return Messages.UnexpectedReserved;
        }

        if (name == "using")
        {
            return "Unexpected token 'using'";
        }

        return "Unexpected identifier '" + name + "'";
    }

    private VariableDeclaration VisitVarDecl(VariableDeclaration vd, bool inForInOfHead)
    {
        BindingKind bk = vd.DeclarationKind switch
        {
            VarKind.Var => BindingKind.Var,
            VarKind.Let => BindingKind.Let,
            _ => BindingKind.Const,
        };
        if (vd.DeclarationKind == VarKind.AwaitUsing && _fn.AwaitPos < 0)
        {
            _fn.AwaitPos = vd.Start;
        }

        bool disposing = vd.DeclarationKind is VarKind.Using or VarKind.AwaitUsing;
        var list = new VariableDeclarator[vd.Declarations.Count];
        bool changed = false;
        for (int i = 0; i < list.Length; i++)
        {
            VariableDeclarator d = vd.Declarations[i];
            Node id = VisitBindingTarget(d.Id, bk);
            Expression? init = d.Init is null ? null : VisitExpr(d.Init);
            if (init is null && !inForInOfHead)
            {
                if (disposing)
                {
                    Report("missing-initializer", Messages.Format(Messages.MissingUsingInit, vd.DeclarationKind == VarKind.Using ? "using" : "await using"), id.Start, id.End);
                }
                else if (vd.DeclarationKind == VarKind.Const)
                {
                    Report("missing-initializer", Messages.MissingConstInit, id.Start, id.End);
                }
                else if (id is not Identifier)
                {
                    Report("missing-initializer", Messages.MissingDestructuringInit, id.Start, id.End);
                }
            }

            if (ReferenceEquals(id, d.Id) && ReferenceEquals(init, d.Init))
            {
                list[i] = d;
            }
            else
            {
                list[i] = new VariableDeclarator(d.Start, d.End, id, init);
                changed = true;
            }
        }

        return changed ? new VariableDeclaration(vd.Start, vd.End, vd.DeclarationKind, list) : vd;
    }

    private Node VisitFunctionDeclaration(FunctionDeclaration fd, StmtCtx ctx)
    {
        FunctionNode f = fd.Function;
        bool isAsync = f.IsAsync;
        bool isGenerator = f.IsGenerator;

        // ctx decides where a declaration is allowed (ECMA-262 14.6, 14.13, B.3.2).
        bool inList = ctx is StmtCtx.List or StmtCtx.LabelledInList;
        int tokStart = isAsync ? SkipTrivia(fd.Start + 5, fd.End) : fd.Start;
        if (!inList)
        {
            string? message = null;
            if (isAsync)
            {
                message = Messages.AsyncFunctionPosition;
            }
            else if (isGenerator)
            {
                message = Messages.GeneratorPosition;
            }
            else if (_strict)
            {
                message = Messages.StrictFunctionPosition;
            }
            else if (ctx != StmtCtx.IfBody)
            {
                message = Messages.SloppyFunctionPosition;
            }

            if (message is not null)
            {
                Report("function-position", message, tokStart, tokStart + 8);
            }
        }
        else if (ctx == StmtCtx.LabelledInList && (isAsync || isGenerator))
        {
            Report("function-position", isAsync ? Messages.AsyncFunctionPosition : Messages.GeneratorPosition, tokStart, tokStart + 8);
        }
        else if (ctx == StmtCtx.LabelledInList && _strict)
        {
            Report("function-position", Messages.StrictFunctionPosition, tokStart, tokStart + 8);
        }

        // B.3.3: `if (x) function f(){}` behaves as if the declaration were in a block.
        Scope? blockScope = !inList && ctx == StmtCtx.IfBody ? PushScope(ScopeKind.Block, fd.Start) : null;
        FunctionDeclaration decl = VisitDeclaredFunction(fd, allowAnonymous: false);
        if (blockScope is not null)
        {
            PopScope();
            return new BlockStatement(fd.Start, decl.End, [decl], blockScope);
        }

        return decl;
    }

    /// <summary>A function declaration: its name is checked and declared around the function (the parser declares it once the function has been read).</summary>
    private FunctionDeclaration VisitDeclaredFunction(FunctionDeclaration fd, bool allowAnonymous)
    {
        FunctionNode f = fd.Function;
        Identifier? id = f.Id;
        if (id is not null)
        {
            CheckBindingIdentifier(id);
        }
        else if (!allowAnonymous)
        {
            int paren = FindToken(fd.Start, f.End, "(");
            Report("function-name-required", Messages.FunctionNameRequired, paren < 0 ? fd.Start : paren, paren < 0 ? fd.End : paren + 1);
        }

        FunctionNode newFn = VisitFunctionCore(f, FunctionFlavor.Normal);

        // The declaration object carries analysis results (the Annex B mark), so each analysis makes its own.
        var decl = new FunctionDeclaration(fd.Start, fd.End, newFn, false);

        if (id is not null)
        {
            ScopeRules.DeclareFunctionName(_scope, _strict, decl, id.Name, id.Span, !f.IsAsync && !f.IsGenerator, this);
        }

        return decl;
    }

    private ClassDeclaration VisitClassDeclaration(ClassDeclaration cd)
    {
        ClassNode c = VisitClass(cd.Class, declaration: true);
        return new ClassDeclaration(cd.Start, cd.End, c);
    }

    // ---- control flow ----------------------------------------------------------------------

    private Node VisitLoopBody(Node body)
    {
        _fn.LoopDepth++;
        _fn.BreakDepth++;
        Node result = VisitStmt(body, StmtCtx.Single);
        _fn.LoopDepth--;
        _fn.BreakDepth--;
        return result;
    }

    private ForStatement VisitFor(ForStatement fs)
    {
        Scope forScope = PushScope(ScopeKind.For, fs.Start);
        try
        {
            bool lexicalHead = false;
            Node? init = null;
            if (fs.Init is VariableDeclaration vd)
            {
                init = VisitVarDecl(vd, inForInOfHead: false);
                lexicalHead = vd.DeclarationKind != VarKind.Var;
            }
            else if (fs.Init is Expression e)
            {
                init = VisitExpr(e);
            }

            Expression? test = fs.Test is null ? null : VisitExpr(fs.Test);
            Expression? update = fs.Update is null ? null : VisitExpr(fs.Update);
            Node body = VisitLoopBody(fs.Body);
            return new ForStatement(fs.Start, fs.End, init, test, update, body, lexicalHead ? forScope : null);
        }
        finally
        {
            PopScope();
        }
    }

    private Node VisitForInOf(Node loop, Node left, Expression right, Node body, bool isOf, bool isAwait)
    {
        if (isAwait && !_fn.IsAsync)
        {
            int at = SkipTrivia(loop.Start + 3, loop.End);
            Report("unexpected-token", Messages.UnexpectedReserved, at, at + 5);
        }

        Scope forScope = PushScope(ScopeKind.For, loop.Start);
        try
        {
            bool lexicalHead = false;
            Node newLeft;
            if (left is VariableDeclaration vd)
            {
                newLeft = VisitVarDecl(vd, inForInOfHead: true);
                lexicalHead = vd.DeclarationKind != VarKind.Var;
                if (!isOf && vd.DeclarationKind is VarKind.Using or VarKind.AwaitUsing)
                {
                    Report("using-in-for-in", Messages.UsingInForIn, vd.Start, vd.Declarations[0].Id.End);
                }

                if (vd.Declarations.Count != 1)
                {
                    Report("for-in-of-bindings", Messages.InvalidLhsInFor, vd.Start, vd.End);
                }
                else if (vd.Declarations[0].Init is { } declInit)
                {
                    string kind = isOf ? "for-of" : "for-in";
                    bool allowed = !isOf && !_strict && vd.DeclarationKind == VarKind.Var && vd.Declarations[0].Id is Identifier;
                    if (!allowed)
                    {
                        Report("for-in-of-initializer", Messages.Format(Messages.ForInOfInit, kind), vd.Declarations[0].Id.Start, declInit.End);
                    }
                }
            }
            else
            {
                if (isOf && StartsWithIdentifier(left, "let"))
                {
                    Report("for-of-let", Messages.ForOfLet, left.Start, left.End);
                }

                // `for (async of x)` is refused by the grammar (ECMA-262 14.7.5), but a tree has no token: its identifier `async` is the name
                // written with an escape, which is allowed, so nothing is reported.
                newLeft = VisitAssignTarget(left, topLevel: true, forHead: true);
            }

            Expression newRight = VisitExpr(right);
            Node newBody = VisitLoopBody(body);
            Scope? scope = lexicalHead ? forScope : null;
            if (isOf)
            {
                return new ForOfStatement(loop.Start, loop.End, newLeft, newRight, newBody, isAwait, scope);
            }

            return new ForInStatement(loop.Start, loop.End, newLeft, newRight, newBody, scope);
        }
        finally
        {
            PopScope();
        }
    }

    /// <summary>True when the first token of the expression is the plain identifier <paramref name="name"/> (the start of <c>let.x</c> or <c>let[0]</c>).</summary>
    private static bool StartsWithIdentifier(Node n, string name)
    {
        while (true)
        {
            switch (n)
            {
                case Identifier id:
                    return id.Name == name && !id.IsParenthesized;
                case Expression { IsParenthesized: true }:
                    return false;
                case MemberExpression m:
                    n = m.Object;
                    break;
                case CallExpression c:
                    n = c.Callee;
                    break;
                case TaggedTemplate t:
                    n = t.Tag;
                    break;
                case ChainExpression ch:
                    n = ch.Expression;
                    break;
                default:
                    return false;
            }
        }
    }

    private Node VisitBreakContinue(Node stmt, Identifier? label, bool isBreak)
    {
        if (label is not null)
        {
            CheckIdentifierReference(label);
            LabelInfo? found = null;
            foreach (LabelInfo l in _fn.Labels ?? [])
            {
                if (l.Name == label.Name)
                {
                    found = l;
                }
            }

            if (found is null)
            {
                Report("undefined-label", Messages.Format(Messages.UndefinedLabel, label.Name), label.Start, label.End);
            }
            else if (!isBreak && !found.IsLoop)
            {
                Report("illegal-continue", Messages.Format(Messages.IllegalContinueTarget, label.Name), label.Start, label.End);
            }
        }
        else if (isBreak ? _fn.BreakDepth == 0 : _fn.LoopDepth == 0)
        {
            int len = isBreak ? 5 : 8;
            Report(isBreak ? "illegal-break" : "illegal-continue", isBreak ? Messages.IllegalBreak : Messages.IllegalContinue, stmt.Start, stmt.Start + len);
        }

        return stmt;
    }

    private LabeledStatement VisitLabeled(LabeledStatement ls, StmtCtx ctx)
    {
        Identifier label = ls.Label;

        // The label is an IdentifierReference-like name (yield/await rules apply).
        CheckIdentifierReference(label);
        foreach (LabelInfo l in _fn.Labels ?? [])
        {
            if (l.Name == label.Name)
            {
                Report("duplicate-label", Messages.Format(Messages.DuplicateLabel, label.Name), label.Start, label.End);
            }
        }

        Node end = ls.Body;
        while (end is LabeledStatement inner)
        {
            end = inner.Body;
        }

        var info = new LabelInfo { Name = label.Name, LabelStart = ls.Start, BodyStart = ls.Body.Start, IsLoop = end is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement };
        (_fn.Labels ??= []).Add(info);
        StmtCtx inside = ctx is StmtCtx.List or StmtCtx.LabelledInList ? StmtCtx.LabelledInList : StmtCtx.LabelledInSingle;
        // A labelled function declaration is no statement level of its own to the parser, so not here either.
        Node body = ls.Body is FunctionDeclaration ? VisitStmtCore(ls.Body, inside, prologue: false) : VisitStmt(ls.Body, inside);
        _fn.Labels.Remove(info);
        return Finish(ls, label, body);
    }

    private TryStatement VisitTry(TryStatement ts)
    {
        BlockStatement block = VisitBlock(ts.Block);
        CatchClause? handler = null;
        if (ts.Handler is { } cc)
        {
            Scope scope = PushScope(ScopeKind.Catch, cc.Start);
            Node? param = null;
            if (cc.Param is not null)
            {
                param = VisitBindingTarget(cc.Param, BindingKind.CatchParameter);
                scope.SimpleCatchParameter = param is Identifier;
            }

            // The block's declarations live in the catch scope so they clash with the parameter (14.15.1).
            var body = new List<Node>(cc.Body.Body.Count);
            foreach (Node st in cc.Body.Body)
            {
                body.Add(VisitStmt(st, StmtCtx.List));
            }

            PopScope();
            handler = new CatchClause(cc.Start, cc.End, param, new BlockStatement(cc.Body.Start, cc.Body.End, body, null), scope);
        }

        BlockStatement? finalizer = ts.Finalizer is null ? null : VisitBlock(ts.Finalizer);
        if (handler is null && finalizer is null)
        {
            // V8 points at the end of the try block.
            Diagnostic? d = Report("missing-catch-or-finally", Messages.MissingCatchOrFinally, ts.Block.End - 1, ts.Block.End);
            d?.SecondaryLabels.Add(new Label(new Span(ts.Start, ts.Block.Start + 1), "this `try` needs one of them"));
        }

        return new TryStatement(ts.Start, ts.End, block, handler, finalizer);
    }

    private SwitchStatement VisitSwitch(SwitchStatement sw)
    {
        Expression disc = VisitExpr(sw.Discriminant);
        Scope scope = PushScope(ScopeKind.Switch, disc.End);
        _fn.BreakDepth++;
        bool seenDefault = false;
        var cases = new SwitchCase[sw.Cases.Count];
        for (int i = 0; i < cases.Length; i++)
        {
            SwitchCase c = sw.Cases[i];
            Expression? test = null;
            if (c.Test is not null)
            {
                test = VisitExpr(c.Test);
            }
            else
            {
                if (seenDefault)
                {
                    Report("multiple-defaults", Messages.MultipleDefaults, c.Start, c.Start + 7);
                }

                seenDefault = true;
            }

            var body = new List<Node>(c.Consequent.Count);
            foreach (Node st in c.Consequent)
            {
                body.Add(VisitStmt(st, StmtCtx.List));
            }

            cases[i] = new SwitchCase(c.Start, c.End, test, body);
        }

        _fn.BreakDepth--;
        PopScope();
        return new SwitchStatement(sw.Start, sw.End, disc, cases, scope);
    }
}
