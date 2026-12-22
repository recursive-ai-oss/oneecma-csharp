namespace RecursiveAI.OneEcma.TypeScript.Syntax;

public sealed partial class Parser
{
    // ---------- statements ----------

    private Statement ParseStatement()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (++_depth > 400)
        {
            _depth--;
            Error("Nesting too deep.");
            Next();
            return new EmptyStatement();
        }

        try
        {
            return ParseStatementCore();
        }
        finally
        {
            _depth--;
        }
    }

    private bool PeekIsNameOnSameLine()
    {
        var p = Peek();
        return p.Kind == TokenKind.Identifier && !p.NewlineBefore;
    }

    private Statement ParseStatementCore()
    {
        var st = _t;
        var doc = DocOf(_t);
        List<Decorator> decs = AtPunct("@") ? ParseDecorators() : [];
        Modifiers mods = 0;

        if (At("export"))
        {
            var r = ParseExportPrefix(st, decs, out Modifiers exportMods, out var moreDecs);
            if (r is not null)
            {
                return r;
            }

            mods |= exportMods;
            decs = [.. decs, .. moreDecs];
        }

        while (true)
        {
            if (At("declare") && PeekIsNameOnSameLine())
            {
                mods |= Modifiers.Declare;
                Next();
            }
            else if (At("abstract") && Peek().Is("class"))
            {
                mods |= Modifiers.Abstract;
                Next();
            }
            else if (At("async") && Peek() is { NewlineBefore: false } ap && ap.Is("function"))
            {
                mods |= Modifiers.Async;
                Next();
            }
            else
            {
                break;
            }
        }

        bool hasPrefix = mods != 0 || decs.Count > 0;
        Declaration? decl = null;
        if (At("await") && Peek() is { NewlineBefore: false } au && au.Is("using"))
        {
            Unsupported(LanguageFeature.AwaitUsingDeclaration, "TS9007", "'await using' declaration", _t.Span);
            Next();
            decl = ParseVariableStatement(st);
        }
        else if (At("using") && PeekIsNameOnSameLine() && !Peek().Is("in") && !Peek().Is("of"))
        {
            Unsupported(LanguageFeature.UsingDeclaration, "TS9007", "'using' declaration", _t.Span);
            decl = ParseVariableStatement(st);
        }
        else if (At("var") || (At("let") && LetStartsDeclaration()) || (At("const") && !Peek().Is("enum")))
        {
            decl = ParseVariableStatement(st);
        }
        else if (At("const") && Peek().Is("enum"))
        {
            Next();
            mods |= Modifiers.Const;
            decl = ParseEnum(st);
        }
        else if (At("function"))
        {
            decl = ParseFunctionDeclaration(st, mods);
        }
        else if (At("class"))
        {
            decl = ParseClassDeclaration(st);
        }
        else if (At("interface") && PeekIsNameOnSameLine())
        {
            decl = ParseInterface(st);
        }
        else if (At("type") && PeekIsNameOnSameLine())
        {
            decl = ParseTypeAlias(st);
        }
        else if (At("enum"))
        {
            decl = ParseEnum(st);
        }
        else if ((At("namespace") && PeekIsNameOnSameLine()) || (At("module") && Peek() is { NewlineBefore: false, Kind: TokenKind.Identifier or TokenKind.String }))
        {
            decl = ParseUnsupportedModule(st, At("namespace") ? "namespace" : "module");
        }
        else if (At("global") && (mods & Modifiers.Declare) != 0 && Peek().IsPunct("{"))
        {
            decl = ParseUnsupportedModule(st, "declare global");
        }
        else if (hasPrefix)
        {
            Error("Declaration expected.", "TS1128");
            return new EmptyStatement { Span = st.Span };
        }

        if (decl is not null)
        {
            decl.JsDoc = doc;
            decl.Decorators = decs;
            decl.Modifiers |= mods;
            decl.Span = new SourceSpan(st.Start, Math.Max(_prevEnd, st.Start), st.Line, st.Column);
            return decl;
        }

        return ParseNonDeclarationStatement(st);
    }

    private bool LetStartsDeclaration()
    {
        var p = Peek();
        return (p.Kind == TokenKind.Identifier && p.Text is not ("in" or "instanceof")) || p.IsPunct("[") || p.IsPunct("{");
    }

    private Statement ParseNonDeclarationStatement(Token st)
    {
        if (_t.Kind == TokenKind.Punct)
        {
            switch (_t.Text)
            {
                case "{":
                    return ParseBlock();
                case ";":
                    Next();
                    return Fin(new EmptyStatement(), st);
                case "}":
                    Error("Declaration or statement expected.", "TS1128");
                    Next();
                    return Fin(new EmptyStatement(), st);
            }
        }

        if (_t.Kind == TokenKind.Identifier && !_t.Escaped)
        {
            switch (_t.Text)
            {
                case "if": return ParseIf(st);
                case "for": return ParseFor(st);
                case "while":
                    {
                        Next();
                        Expect("(");
                        var test = ParseExpressionAllowIn();
                        Expect(")");
                        var body = ParseStatement();
                        return Fin(new WhileStatement { Test = test, Body = body }, st);
                    }

                case "do":
                    {
                        Next();
                        var body = ParseStatement();
                        Expect("while");
                        Expect("(");
                        var test = ParseExpressionAllowIn();
                        Expect(")");
                        if (AtPunct(";"))
                        {
                            Next();
                        }

                        return Fin(new DoWhileStatement { Body = body, Test = test }, st);
                    }

                case "return":
                    {
                        Next();
                        Expression? arg = null;
                        if (!AtPunct(";") && !AtPunct("}") && _t.Kind != TokenKind.EOF && !_t.NewlineBefore)
                        {
                            arg = ParseExpressionAllowIn();
                        }

                        ConsumeSemicolon();
                        return Fin(new ReturnStatement { Argument = arg }, st);
                    }

                case "break" or "continue":
                    {
                        bool isBreak = _t.Text == "break";
                        Next();
                        Identifier? label = null;
                        if (AtIdentifier && !_t.NewlineBefore)
                        {
                            label = ParseIdentifier();
                        }

                        ConsumeSemicolon();
                        return isBreak ? Fin(new BreakStatement { Label = label }, st) : Fin(new ContinueStatement { Label = label }, st);
                    }

                case "throw":
                    {
                        Next();
                        if (_t.NewlineBefore)
                        {
                            Error("Line break not permitted here.", "TS1142");
                        }

                        var arg = ParseExpressionAllowIn();
                        ConsumeSemicolon();
                        return Fin(new ThrowStatement { Argument = arg }, st);
                    }

                case "try": return ParseTry(st);
                case "switch": return ParseSwitch(st);
                case "debugger":
                    Next();
                    ConsumeSemicolon();
                    return Fin(new DebuggerStatement(), st);
                case "with":
                    {
                        Next();
                        Expect("(");
                        var o = ParseExpressionAllowIn();
                        Expect(")");
                        var body = ParseStatement();
                        return Fin(new WithStatement { Object = o, Body = body }, st);
                    }

                case "import":
                    {
                        var p = Peek();
                        if (!p.IsPunct("(") && !p.IsPunct("."))
                        {
                            return ParseImport(st);
                        }

                        break;
                    }
            }

            if (AtIdentifier && Peek().IsPunct(":"))
            {
                var label = ParseIdentifier();
                Next();
                var body = ParseStatement();
                return Fin(new LabeledStatement { Label = label, Body = body }, st);
            }
        }

        var e = ParseExpressionAllowIn();
        ConsumeSemicolon();
        return Fin(new ExpressionStatement { Expression = e }, st);
    }

    private Block ParseBlock()
    {
        var st = _t;
        Expect("{");
        var list = ParseStatementsUntilBrace();
        Expect("}");
        return Fin(new Block { Statements = list }, st);
    }

    private List<Statement> ParseStatementsUntilBrace()
    {
        var list = new List<Statement>();
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            list.Add(ParseStatement());
            if (_t.Start == before)
            {
                Next();
            }
        }

        return list;
    }

    private Block ParseFunctionBody(bool isAsync, bool isGenerator)
    {
        bool oldNoIn = _noIn, oldGen = _inGenerator;
        _noIn = false;
        _inGenerator = isGenerator;
        bool oldAwait = _awaitKw;
        _awaitKw = isAsync;
        try
        {
            return ParseBlock();
        }
        finally
        {
            _awaitKw = oldAwait;
            _noIn = oldNoIn;
            _inGenerator = oldGen;
        }
    }

    private IfStatement ParseIf(Token st)
    {
        Next();
        Expect("(");
        var test = ParseExpressionAllowIn();
        Expect(")");
        var cons = ParseStatement();
        Statement? alt = null;
        if (Eat("else"))
        {
            alt = ParseStatement();
        }

        return Fin(new IfStatement { Test = test, Consequent = cons, Alternate = alt }, st);
    }

    private Statement ParseFor(Token st)
    {
        Next();
        bool isAwait = false;
        if (At("await"))
        {
            isAwait = true;
            Next();
        }

        Expect("(");
        Node? init = null;
        var initTok = _t;
        if (AtPunct(";"))
        {
            // no init
        }
        else
        {
            bool oldNoIn = _noIn;
            _noIn = true;
            try
            {
                if (At("using") && PeekIsNameOnSameLine() && !Peek().Is("of") && !Peek().Is("in"))
                {
                    Unsupported(LanguageFeature.UsingDeclaration, "TS9007", "'using' declaration", _t.Span);
                    init = ParseVariableDeclarationList();
                }
                else if (At("var") || At("const") || (At("let") && LetStartsDeclaration()))
                {
                    init = ParseVariableDeclarationList();
                }
                else
                {
                    init = ParseExpression();
                }
            }
            finally
            {
                _noIn = oldNoIn;
            }
        }

        if (init is not null && (At("of") || At("in")))
        {
            bool isOf = At("of");
            Next();
            var right = isOf ? ParseAssignAllowIn() : ParseExpressionAllowIn();
            Expect(")");
            var body = ParseStatement();
            return isOf
                ? Fin(new ForOfStatement { IsAwait = isAwait, Left = init, Right = right, Body = body }, st)
                : Fin(new ForInStatement { Left = init, Right = right, Body = body }, st);
        }

        Expect(";");
        Expression? test = AtPunct(";") ? null : ParseExpressionAllowIn();
        Expect(";");
        Expression? update = AtPunct(")") ? null : ParseExpressionAllowIn();
        Expect(")");
        var b = ParseStatement();
        _ = initTok;
        return Fin(new ForStatement { Init = init, Test = test, Update = update, Body = b }, st);
    }

    private TryStatement ParseTry(Token st)
    {
        Next();
        var block = ParseBlock();
        CatchClause? handler = null;
        Block? fin = null;
        if (At("catch"))
        {
            var cs = _t;
            Next();
            Expression? param = null;
            TypeNode? pt = null;
            if (Eat("("))
            {
                param = ParseBindingTarget();
                if (Eat(":"))
                {
                    pt = ParseType();
                }

                Expect(")");
            }

            var body = ParseBlock();
            handler = Fin(new CatchClause { Param = param, ParamType = pt, Body = body }, cs);
        }

        if (Eat("finally"))
        {
            fin = ParseBlock();
        }

        if (handler is null && fin is null)
        {
            Error("'catch' or 'finally' expected.", "TS1472");
        }

        return Fin(new TryStatement { Block = block, Handler = handler, Finalizer = fin }, st);
    }

    private SwitchStatement ParseSwitch(Token st)
    {
        Next();
        Expect("(");
        var d = ParseExpressionAllowIn();
        Expect(")");
        Expect("{");
        var cases = new List<SwitchCase>();
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            var cs = _t;
            Expression? test = null;
            if (Eat("case"))
            {
                test = ParseExpressionAllowIn();
            }
            else if (!Eat("default"))
            {
                Error("'case' or 'default' expected.", "TS1130");
                Next();
                continue;
            }

            Expect(":");
            var body = new List<Statement>();
            while (!AtPunct("}") && !At("case") && !At("default") && _t.Kind != TokenKind.EOF)
            {
                int before = _t.Start;
                body.Add(ParseStatement());
                if (_t.Start == before)
                {
                    Next();
                }
            }

            cases.Add(Fin(new SwitchCase { Test = test, Consequent = body }, cs));
        }

        Expect("}");
        return Fin(new SwitchStatement { Discriminant = d, Cases = cases }, st);
    }

    // ---------- variables ----------

    private VariableStatement ParseVariableStatement(Token st)
    {
        var list = ParseVariableDeclarationList();
        ConsumeSemicolon();
        return new VariableStatement { List = list };
    }

    private VariableDeclarationList ParseVariableDeclarationList()
    {
        var st = _t;
        var kind = _t.Text switch { "var" => VariableKind.Var, "let" => VariableKind.Let, _ => VariableKind.Const };
        Next();
        var decls = new List<VariableDeclarator>();
        do
        {
            var ds = _t;
            var name = ParseBindingTarget();
            bool definite = false;
            if (AtPunct("!") && !_t.NewlineBefore)
            {
                definite = true;
                Next();
            }

            TypeNode? type = null;
            if (Eat(":"))
            {
                type = ParseType();
            }

            Expression? init = null;
            if (Eat("="))
            {
                init = ParseAssign();
            }

            decls.Add(Fin(new VariableDeclarator { Name = name, IsDefinite = definite, Type = type, Initializer = init }, ds));
        }
        while (Eat(","));

        return Fin(new VariableDeclarationList { Kind = kind, Declarations = decls }, st);
    }

    private Expression ParseBindingTarget()
    {
        if (AtPunct("{"))
        {
            return ParseObjectBindingPattern();
        }

        if (AtPunct("["))
        {
            return ParseArrayBindingPattern();
        }

        return ParseIdentifier();
    }

    private ObjectBindingPattern ParseObjectBindingPattern()
    {
        var st = _t;
        Expect("{");
        var els = new List<BindingElement>();
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            var es = _t;
            bool rest = Eat("...");
            Node? propName = null;
            Expression target;
            if (rest)
            {
                target = ParseIdentifier();
            }
            else
            {
                var key = ParsePropertyName();
                if (Eat(":"))
                {
                    propName = key;
                    target = ParseBindingTarget();
                }
                else
                {
                    target = key as Identifier ?? new Identifier { Name = "", Span = key.Span };
                    if (key is not Identifier)
                    {
                        ErrorAt(key.Span, "Identifier expected.", "TS1003");
                    }
                }
            }

            Expression? init = null;
            if (Eat("="))
            {
                init = ParseAssignAllowIn();
            }

            els.Add(Fin(new BindingElement { PropertyName = propName, Name = target, Initializer = init, IsRest = rest }, es));
            if (!Eat(",") && !AtPunct("}"))
            {
                Error("',' expected.");
                if (_t.Start == before)
                {
                    break;
                }
            }
        }

        Expect("}");
        return Fin(new ObjectBindingPattern { Elements = els }, st);
    }

    private ArrayBindingPattern ParseArrayBindingPattern()
    {
        var st = _t;
        Expect("[");
        var els = new List<BindingElement?>();
        while (!AtPunct("]") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            if (AtPunct(","))
            {
                Next();
                els.Add(null);
                continue;
            }

            var es = _t;
            bool rest = Eat("...");
            var target = ParseBindingTarget();
            Expression? init = null;
            if (Eat("="))
            {
                init = ParseAssignAllowIn();
            }

            els.Add(Fin(new BindingElement { Name = target, Initializer = init, IsRest = rest }, es));
            if (!Eat(",") && !AtPunct("]"))
            {
                Error("',' expected.");
                if (_t.Start == before)
                {
                    break;
                }
            }
        }

        Expect("]");
        return Fin(new ArrayBindingPattern { Elements = els }, st);
    }

    // ---------- declarations ----------

    private List<Decorator> ParseDecorators()
    {
        var list = new List<Decorator>();
        while (AtPunct("@"))
        {
            var st = _t;
            Supported(LanguageFeature.Decorator, "decorator", st.Span);
            Next();
            // @name, @a.b, @name(args), @(expr)
            Expression e;
            if (AtPunct("("))
            {
                var ps = _t;
                Next();
                var inner = ParseAssignAllowIn();
                Expect(")");
                e = Fin(new ParenthesizedExpression { Expression = inner }, ps);
            }
            else
            {
                var idst = _t;
                var id = ParseIdentifierName();
                _refs.Add(id.Name);
                e = id;
                IReadOnlyList<TypeNode> decTypeArgs = [];
                while (AtPunct("."))
                {
                    Next();
                    var prop = _t.Kind == TokenKind.PrivateName ? (Expression)ParsePrivateName() : ParseIdentifierName();
                    e = Fin(new MemberExpression { Object = e, Property = prop }, idst);
                }

                if (AtPunct("<") && AfterTypeList(_t) is { } next && next.IsPunct("("))
                {
                    decTypeArgs = Try(() => { var l = ParseTypeArguments(); return AtPunct("(") ? l : null; }) ?? [];
                }

                if (AtPunct("("))
                {
                    var args = ParseArguments();
                    e = Fin(new CallExpression { Callee = e, TypeArguments = decTypeArgs, Arguments = args }, idst);
                }
            }

            var d = new Decorator { Expression = e };
            if (e is CallExpression call)
            {
                d.IsCall = true;
                d.Arguments = call.Arguments;
                d.Name = DottedName(call.Callee);
            }
            else
            {
                d.Name = DottedName(e);
            }

            list.Add(Fin(d, st));
        }

        return list;
    }

    private static string? DottedName(Expression e) => DeepSource.Checked(e) switch
    {
        Identifier i => i.Name,
        MemberExpression { Property: Identifier p } m when DottedName(m.Object) is { } l => l + "." + p.Name,
        _ => null,
    };

    private PrivateIdentifier ParsePrivateName()
    {
        var st = _t;
        string n = _t.Text;
        Next();
        return Fin(new PrivateIdentifier { Name = n }, st);
    }

    private Statement? ParseExportPrefix(Token st, IReadOnlyList<Decorator> decs, out Modifiers mods, out IReadOnlyList<Decorator> moreDecs)
    {
        mods = Modifiers.Export;
        moreDecs = [];
        Next(); // export
        if (At("default"))
        {
            Next();
            mods |= Modifiers.Default;
            if (AtPunct("@"))
            {
                moreDecs = ParseDecorators();
            }

            if (At("class") || At("function") || (At("abstract") && Peek().Is("class")) || (At("async") && Peek() is { NewlineBefore: false } p && p.Is("function")) ||
                (At("interface") && PeekIsNameOnSameLine()))
            {
                return null;
            }

            var e = ParseAssignAllowIn();
            ConsumeSemicolon();
            return Fin(new ExportDefaultExpression { Expression = e }, st);
        }

        if (AtPunct("{") || AtPunct("*") || (At("type") && Peek() is var tp && (tp.IsPunct("{") || tp.IsPunct("*"))))
        {
            bool typeOnly = false;
            if (At("type"))
            {
                typeOnly = true;
                Next();
            }

            if (AtPunct("*"))
            {
                Next();
                Node? alias = null;
                if (Eat("as"))
                {
                    alias = _t.Kind == TokenKind.String ? ParseStringLiteral() : ParseIdentifierName();
                }

                Expect("from");
                var (src, raw) = ParseModuleSource();
                SkipImportAttributes();
                ConsumeSemicolon();
                return Fin(new ExportAllDeclaration { IsTypeOnly = typeOnly, Alias = alias, Source = src, SourceRaw = raw }, st);
            }

            Next(); // {
            var specs = new List<ExportSpecifier>();
            while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
            {
                int before = _t.Start;
                var ss = _t;
                bool tOnly = false;
                if (At("type") && Peek() is var n && (n.Kind == TokenKind.Identifier || n.Kind == TokenKind.String) && !n.Is("as"))
                {
                    tOnly = true;
                    Next();
                }

                Node local = _t.Kind == TokenKind.String ? ParseStringLiteral() : ParseIdentifierName();
                Node? exported = null;
                if (Eat("as"))
                {
                    exported = _t.Kind == TokenKind.String ? ParseStringLiteral() : ParseIdentifierName();
                }

                specs.Add(Fin(new ExportSpecifier { Local = local, Exported = exported, IsTypeOnly = tOnly }, ss));
                if (!Eat(",") && !AtPunct("}"))
                {
                    Error("',' expected.");
                    if (_t.Start == before)
                    {
                        break;
                    }
                }
            }

            Expect("}");
            string? source = null, sourceRaw = null;
            if (Eat("from"))
            {
                (source, sourceRaw) = ParseModuleSource();
                SkipImportAttributes();
            }
            else if (!typeOnly)
            {
                foreach (var s in specs.Where(s => !s.IsTypeOnly))
                {
                    if (s.Local is Identifier li)
                    {
                        _refs.Add(li.Name);
                    }
                }
            }

            ConsumeSemicolon();
            return Fin(new ExportNamedDeclaration { IsTypeOnly = typeOnly, Specifiers = specs, Source = source, SourceRaw = sourceRaw }, st);
        }

        if (AtPunct("="))
        {
            Unsupported(LanguageFeature.ExportAssignment, "TS9006", "'export =' (CommonJS interop)", st.Span);
            Next();
            ParseAssignAllowIn();
            ConsumeSemicolon();
            return Fin(new ExportAssignment(), st);
        }

        if (At("import"))
        {
            Unsupported(LanguageFeature.ImportAlias, "TS9006", "'export import' alias", st.Span);
            Next();
            while (_t.Kind != TokenKind.EOF && !AtPunct(";") && !_t.NewlineBefore)
            {
                Next();
            }

            if (AtPunct(";"))
            {
                Next();
            }

            return Fin(new ExportAssignment(), st);
        }

        if (At("as") && Peek().Is("namespace"))
        {
            Unsupported(LanguageFeature.NamespaceExport, "TS9001", "'export as namespace'", st.Span);
            while (_t.Kind != TokenKind.EOF && !AtPunct(";") && !_t.NewlineBefore)
            {
                Next();
            }

            if (AtPunct(";"))
            {
                Next();
            }

            return Fin(new ExportAssignment(), st);
        }

        if (AtPunct("@"))
        {
            moreDecs = ParseDecorators();
        }

        _ = decs;
        return null; // a declaration follows
    }

    private (string Value, string Raw) ParseModuleSource()
    {
        if (_t.Kind != TokenKind.String)
        {
            Error("String literal expected.", "TS1141");
            return ("", "\"\"");
        }

        string v = _t.Text;
        string raw = _file.Text.Substring(_t.Start, _t.End - _t.Start);
        Next();
        return (v, raw);
    }

    private LiteralExpression ParseStringLiteral()
    {
        var st = _t;
        var lit = new LiteralExpression { Kind = LiteralKind.String, Value = _t.Text, Raw = _file.Text.Substring(_t.Start, _t.End - _t.Start) };
        Next();
        return Fin(lit, st);
    }

    private void SkipImportAttributes()
    {
        if ((At("with") || At("assert")) && Peek().IsPunct("{") && !_t.NewlineBefore)
        {
            Next();
            ParseObjectLiteral();
        }
    }

    private Statement ParseImport(Token st)
    {
        Next(); // import
        var decl = new ImportDeclaration();
        if (_t.Kind == TokenKind.String)
        {
            (decl.Source, decl.SourceRaw) = ParseModuleSource();
            SkipImportAttributes();
            ConsumeSemicolon();
            return Fin(decl, st);
        }

        if (At("type") && Peek() is var tp && !tp.Is("from") && (tp.Kind == TokenKind.Identifier || tp.IsPunct("{") || tp.IsPunct("*")))
        {
            decl.IsTypeOnly = true;
            Next();
        }
        else if (At("type") && Peek().Is("from") && Peek2IsFromIdent())
        {
            // `import type from "x"` imports a default named `type`; leave as is
        }

        if (AtIdentifier)
        {
            decl.DefaultName = ParseIdentifier();
            if (AtPunct("="))
            {
                Unsupported(LanguageFeature.ImportAlias, "TS9006", "'import x = ...' (import alias / require)", st.Span);
                while (_t.Kind != TokenKind.EOF && !AtPunct(";") && !_t.NewlineBefore)
                {
                    Next();
                }

                ConsumeSemicolon();
                return Fin(new ExportAssignment(), st);
            }

            if (!Eat(","))
            {
                goto From;
            }
        }

        if (AtPunct("*"))
        {
            Next();
            Expect("as");
            decl.NamespaceName = ParseIdentifier();
        }
        else if (AtPunct("{"))
        {
            decl.HasNamedClause = true;
            Next();
            var list = new List<ImportSpecifier>();
            while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
            {
                int before = _t.Start;
                var ss = _t;
                bool tOnly = false;
                if (At("type") && Peek() is var n && (n.Kind == TokenKind.Identifier || n.Kind == TokenKind.String) && !(n.Is("as") && false))
                {
                    // `type as as x`, `type as` etc. are rare; treat `type X` as modifier unless followed by `as` + `,`/`}`
                    var m = MarkState();
                    Next();
                    if (At("as") && (Peek().IsPunct(",") || Peek().IsPunct("}")))
                    {
                        Reset(m); // `type as` -> imports a binding named `type` as `as`... keep simple: not a modifier
                    }
                    else
                    {
                        tOnly = true;
                    }
                }

                Node imported = _t.Kind == TokenKind.String ? ParseStringLiteral() : ParseIdentifierName();
                Identifier local;
                if (Eat("as"))
                {
                    local = ParseIdentifier();
                }
                else
                {
                    local = imported as Identifier ?? ParseIdentifier();
                }

                list.Add(Fin(new ImportSpecifier { ImportedName = imported, Imported = imported as Identifier, Local = local, IsTypeOnly = tOnly }, ss));
                if (!Eat(",") && !AtPunct("}"))
                {
                    Error("',' expected.");
                    if (_t.Start == before)
                    {
                        break;
                    }
                }
            }

            Expect("}");
            decl.Named = list;
        }

    From:
        Expect("from");
        (decl.Source, decl.SourceRaw) = ParseModuleSource();
        SkipImportAttributes();
        ConsumeSemicolon();
        return Fin(decl, st);
    }

    private static bool Peek2IsFromIdent() => false;

    private FunctionDeclaration ParseFunctionDeclaration(Token st, Modifiers mods)
    {
        Next(); // function
        bool gen = Eat("*");
        Identifier? name = null;
        if (AtIdentifier)
        {
            name = ParseIdentifier();
        }
        else if ((mods & Modifiers.Default) == 0)
        {
            Error("Identifier expected.", "TS1003");
        }

        bool isAsync = (mods & Modifiers.Async) != 0;
        var tps = ParseTypeParametersOpt();
        var ps = ParseParameters();
        var ret = ParseReturnTypeOpt();
        Block? body = null;
        if (AtPunct("{"))
        {
            body = ParseFunctionBody(isAsync, gen);
        }
        else
        {
            ConsumeSemicolon();
        }

        return new FunctionDeclaration { Name = name, TypeParameters = tps, Parameters = ps, ReturnType = ret, Body = body, IsGenerator = gen };
    }

    private ClassDeclaration ParseClassDeclaration(Token st)
    {
        var c = ParseClassCore(out var name, out var tps, out var ext, out var impls, out var members);
        _ = c;
        return new ClassDeclaration { Name = name, TypeParameters = tps, Extends = ext, Implements = impls, Members = members };
    }

    private bool ParseClassCore(out Identifier? name, out IReadOnlyList<TypeParameter> tps, out HeritageClause? ext, out IReadOnlyList<TypeReferenceType> impls, out IReadOnlyList<Node> members)
    {
        Next(); // class
        name = null;
        if (AtIdentifier && !At("implements") && !At("extends"))
        {
            name = ParseIdentifier();
        }

        tps = ParseTypeParametersOpt();
        ext = null;
        var implList = new List<TypeReferenceType>();
        while (At("extends") || At("implements"))
        {
            if (At("extends"))
            {
                var hs = _t;
                Next();
                var e = ParseLeftHandSideNoTypeArgs();
                IReadOnlyList<TypeNode> targs = [];
                if (AtPunct("<"))
                {
                    targs = ParseTypeArguments();
                }

                ext = Fin(new HeritageClause { Expression = e, TypeArguments = targs }, hs);
                if (At("," ))
                {
                    Error("Classes can only extend a single class.", "TS1174");
                }
            }
            else
            {
                Next();
                do
                {
                    implList.Add(ParseTypeReferenceOnly());
                }
                while (Eat(","));
            }
        }

        impls = implList;
        members = ParseClassBody();
        return true;
    }

    private TypeReferenceType ParseTypeReferenceOnly()
    {
        var t = ParsePrimaryType();
        if (t is TypeReferenceType r)
        {
            return r;
        }

        ErrorAt(t.Span, "Type reference expected.", "TS2499");
        return new TypeReferenceType { Name = new Identifier { Name = "" }, Span = t.Span };
    }

    private InterfaceDeclaration ParseInterface(Token st)
    {
        Next();
        var name = ParseIdentifier();
        var tps = ParseTypeParametersOpt();
        var ext = new List<TypeReferenceType>();
        if (Eat("extends"))
        {
            do
            {
                ext.Add(ParseTypeReferenceOnly());
            }
            while (Eat(","));
        }

        var members = ParseTypeMembers();
        return new InterfaceDeclaration { Name = name, TypeParameters = tps, Extends = ext, Members = members };
    }

    private TypeAliasDeclaration ParseTypeAlias(Token st)
    {
        Next();
        var name = ParseIdentifier();
        var tps = ParseTypeParametersOpt();
        Expect("=");
        var type = ParseType();
        ConsumeSemicolon();
        return new TypeAliasDeclaration { Name = name, TypeParameters = tps, Type = type };
    }

    private EnumDeclaration ParseEnum(Token st)
    {
        Next(); // enum
        var name = ParseIdentifier();
        Expect("{");
        var members = new List<EnumMember>();
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            var ms = _t;
            var doc = DocOf(_t);
            Node key;
            if (_t.Kind == TokenKind.String)
            {
                key = ParseStringLiteral();
            }
            else if (AtPunct("["))
            {
                Error("Computed property names are not allowed in enums.", "TS1164");
                key = ParsePropertyName();
            }
            else
            {
                key = ParseIdentifierName();
            }

            Expression? init = null;
            if (Eat("="))
            {
                init = ParseAssignAllowIn();
            }

            members.Add(Fin(new EnumMember { JsDoc = doc, Name = key, Initializer = init }, ms));
            if (!Eat(",") && !AtPunct("}"))
            {
                Error("',' expected.");
                if (_t.Start == before)
                {
                    break;
                }
            }
        }

        Expect("}");
        Supported(LanguageFeature.Enum, "enum declaration", st.Span);
        return new EnumDeclaration { Name = name, Members = members };
    }

    private UnsupportedDeclaration ParseUnsupportedModule(Token st, string construct)
    {
        // The error is reported on the keyword (for `declare global` that is `global`, preceded by `declare`).
        Unsupported(construct == "declare global" ? LanguageFeature.GlobalAugmentation : construct == "module" ? LanguageFeature.ModuleBlock : LanguageFeature.Namespace, construct == "declare global" ? "TS9002" : "TS9001", construct == "module" ? "'module' block (namespace)" : $"'{construct}'", st.Span);
        if (construct == "declare global")
        {
            Next();
        }
        else
        {
            Next();
            if (_t.Kind == TokenKind.String)
            {
                Next();
            }
            else
            {
                ParseIdentifierName();
                while (Eat("."))
                {
                    ParseIdentifierName();
                }
            }
        }

        if (AtPunct("{"))
        {
            // parse and discard the body with diagnostics muted, so nested content cannot add confusing errors
            _suppress++;
            int pending = _pendingUnsupported.Count;
            try
            {
                ParseBlock();
            }
            finally
            {
                _suppress--;
                _pendingUnsupported.RemoveRange(pending, _pendingUnsupported.Count - pending);
            }
        }
        else
        {
            ConsumeSemicolon();
        }

        return new UnsupportedDeclaration { Construct = construct };
    }
}
