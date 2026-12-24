namespace RecursiveAI.OneEcma.TypeScript.Syntax;

public sealed partial class Parser
{
    // ---------- expression entry points ----------

    private Expression ParseExpression()
    {
        var st = _t;
        var e = ParseAssign();
        if (!AtPunct(","))
        {
            return e;
        }

        var list = new List<Expression> { e };
        while (Eat(","))
        {
            list.Add(ParseAssign());
        }

        return Fin(new SequenceExpression { Expressions = list }, st);
    }

    private Expression ParseExpressionAllowIn()
    {
        bool old = _noIn;
        _noIn = false;
        try
        {
            return ParseExpression();
        }
        finally
        {
            _noIn = old;
        }
    }

    private Expression ParseAssignAllowIn()
    {
        bool old = _noIn;
        _noIn = false;
        try
        {
            return ParseAssign();
        }
        finally
        {
            _noIn = old;
        }
    }

    private static readonly HashSet<string> AssignOps =
        ["=", "+=", "-=", "*=", "/=", "%=", "**=", "<<=", ">>=", ">>>=", "&=", "|=", "^=", "&&=", "||=", "??="];

    private Expression ParseAssign()
    {
        Descend();

        try
        {
            return ParseAssignCore();
        }
        finally
        {
            _depth--;
        }
    }

    private Expression ParseAssignCore()
    {
        var st = _t;
        if (_inGenerator && At("yield"))
        {
            Next();
            bool del = false;
            Expression? arg = null;
            if (!_t.NewlineBefore)
            {
                if (AtPunct("*"))
                {
                    del = true;
                    Next();
                }

                if (del || !(AtPunct(")") || AtPunct("]") || AtPunct("}") || AtPunct(",") || AtPunct(";") || AtPunct(":") || _t.Kind == TokenKind.EOF || At("in") || At("of")))
                {
                    arg = ParseAssign();
                }
            }

            return Fin(new YieldExpression { Argument = arg, IsDelegate = del }, st);
        }

        var arrow = TryParseArrowFunction();
        if (arrow is not null)
        {
            return arrow;
        }

        var left = ParseConditional();
        if (_t.Kind == TokenKind.Punct && AssignOps.Contains(_t.Text))
        {
            string op = _t.Text;
            if (!IsAssignable(left))
            {
                ErrorAt(left.Span, "The left-hand side of an assignment expression must be a variable or a property access.", "TS2364");
            }

            Next();
            var right = ParseAssign();
            return Fin(new AssignmentExpression { Operator = op, Left = left, Right = right }, st);
        }

        return left;
    }

    private static bool IsAssignable(Expression e) => e is Identifier or MemberExpression or ElementAccessExpression or ObjectLiteral or ArrayLiteral
        or ParenthesizedExpression or NonNullExpression or AsExpression or SatisfiesExpression or TypeAssertionExpression or ErrorExpression;

    // ---------- arrow functions ----------

    private ArrowFunction? TryParseArrowFunction()
    {
        var st = _t;
        if (At("async") && Peek() is { NewlineBefore: false } ap)
        {
            if (ap.Kind == TokenKind.Identifier && !Reserved.Contains(ap.Text) && !ap.Is("function"))
            {
                // async x => ...
                var m = MarkState();
                Next();
                if (AtIdentifier && Peek().IsPunct("=>"))
                {
                    return ParseSimpleArrow(st, true);
                }

                Reset(m);
            }
            else if ((ap.IsPunct("(") || ap.IsPunct("<")) && MayBeArrowHead(ap))
            {
                return Try(() =>
                {
                    Next();
                    return ParseArrowRest(st, true);
                });
            }
        }

        if (AtIdentifier && Peek() is { NewlineBefore: false } p && p.IsPunct("=>"))
        {
            return ParseSimpleArrow(st, false);
        }

        if (AtPunct("("))
        {
            switch (ClassifyParen())
            {
                case 2:
                    return ParseArrowRest(st, false);
                case 1 when MayBeArrowHead(_t):
                    return Try(() => ParseArrowRest(st, false));
            }
        }
        else if (AtPunct("<") && MayBeArrowHead(_t))
        {
            return Try(() => ParseArrowRest(st, false));
        }

        return null;
    }

    // 0 = not an arrow, 1 = maybe, 2 = certainly
    private int ClassifyParen()
    {
        var m = MarkState();
        _suppress++;
        try
        {
            Next();
            if (AtPunct(")") || AtPunct("..."))
            {
                return 2;
            }

            if (_t.Kind == TokenKind.Identifier && (AtIdentifier || At("this")))
            {
                Next();
                if (AtPunct(":"))
                {
                    return 2;
                }

                return AtPunct(",") || AtPunct("=") || AtPunct("?") || AtPunct(")") ? 1 : 0;
            }

            return AtPunct("{") || AtPunct("[") ? 1 : 0;
        }
        finally
        {
            _suppress--;
            Reset(m);
        }
    }

    private ArrowFunction ParseSimpleArrow(Token st, bool isAsync)
    {
        var ps = _t;
        var id = ParseIdentifier();
        var p = Fin(new Parameter { Name = id }, ps);
        Expect("=>");
        return Fin(new ArrowFunction { IsAsync = isAsync, Parameters = [p], Body = ParseArrowBody(isAsync) }, st);
    }

    private ArrowFunction? ParseArrowRest(Token st, bool isAsync)
    {
        var tps = ParseTypeParametersOpt();
        if (!AtPunct("("))
        {
            Error("'(' expected.");
            return null;
        }

        var ps = ParseParameters();
        TypeNode? ret = null;
        if (AtPunct(":"))
        {
            Next();
            ret = ParseTypeOrPredicate(false);
        }

        if (!AtPunct("=>") || _t.NewlineBefore)
        {
            Error("'=>' expected.");
            return null;
        }

        Next();
        var body = ParseArrowBody(isAsync);
        return Fin(new ArrowFunction { IsAsync = isAsync, TypeParameters = tps, Parameters = ps, ReturnType = ret, Body = body }, st);
    }

    private Node ParseArrowBody(bool isAsync)
    {
        if (AtPunct("{"))
        {
            return ParseFunctionBody(isAsync, false);
        }

        bool oldAwait = _awaitKw;
        bool oldGen = _inGenerator;
        if (isAsync)
        {
            _awaitKw = true;
        }

        _inGenerator = false;
        try
        {
            return ParseAssign();
        }
        finally
        {
            _awaitKw = oldAwait;
            _inGenerator = oldGen;
        }
    }

    // ---------- conditional / binary ----------

    private Expression ParseConditional()
    {
        var st = _t;
        var test = ParseBinary(0);
        if (!AtPunct("?"))
        {
            return test;
        }

        Next();
        var cons = ParseAssignAllowIn();
        Expect(":");
        var alt = ParseAssign();
        return Fin(new ConditionalExpression { Test = test, Consequent = cons, Alternate = alt }, st);
    }

    private const int RelationalPrecedence = 8;

    private int BinaryPrecedence()
    {
        if (_t.Kind == TokenKind.Punct)
        {
            return _t.Text switch
            {
                "??" => 1,
                "||" => 2,
                "&&" => 3,
                "|" => 4,
                "^" => 5,
                "&" => 6,
                "==" or "!=" or "===" or "!==" => 7,
                "<" or ">" or "<=" or ">=" => RelationalPrecedence,
                "<<" or ">>" or ">>>" => 9,
                "+" or "-" => 10,
                "*" or "/" or "%" => 11,
                "**" => 12,
                _ => -1,
            };
        }

        if (_t.Kind == TokenKind.Identifier && !_t.Escaped)
        {
            switch (_t.Text)
            {
                case "instanceof": return RelationalPrecedence;
                case "in": return _noIn ? -1 : RelationalPrecedence;
                case "as" or "satisfies": return _t.NewlineBefore ? -1 : RelationalPrecedence;
            }
        }

        return -1;
    }

    private Expression ParseBinary(int minPrec)
    {
        int outer = _chain;
        var result = ParseBinaryLinks(minPrec);
        _chain = outer;
        return result;
    }

    private Expression ParseBinaryLinks(int minPrec)
    {
        DeepSource.Check();
        var st = _t;
        // ECMA-262 13.10: `#x in o` is the one expression a private name starts, and only where a relational expression may stand.
        // Everywhere else ParsePrimary rejects the name.
        var left = _t.Kind == TokenKind.PrivateName && minPrec < RelationalPrecedence && !_noIn && Peek().Is("in") ? ParsePrivateName() : ParseUnary();
        while (true)
        {
            if (AtPunct(">"))
            {
                _t = _lx.ScanGreater(_t);
            }

            int prec = BinaryPrecedence();
            if (prec < 0 || prec <= minPrec)
            {
                return left;
            }

            if (_t.Kind == TokenKind.Identifier && _t.Text is "as" or "satisfies")
            {
                bool isAs = _t.Text == "as";
                Link();
                Next();
                TypeNode type;
                if (isAs && At("const") )
                {
                    var cs = _t;
                    Next();
                    type = Fin(new TypeReferenceType { Name = Fin(new Identifier { Name = "const" }, cs) }, cs);
                }
                else
                {
                    type = ParseType();
                }

                left = isAs
                    ? Fin(new AsExpression { Expression = left, Type = type }, st)
                    : Fin(new SatisfiesExpression { Expression = left, Type = type }, st);
                continue;
            }

            string op = _t.Text;
            Next();
            Link();
            Expression right;
            if (op == "**")
            {
                // groups to the right, so a row of them nests
                Descend();
                right = ParseBinary(prec - 1);
                _depth--;
            }
            else
            {
                right = ParseBinary(prec);
            }

            left = Fin(new BinaryExpression { Operator = op, Left = left, Right = right }, st);
        }
    }

    private Expression ParseUnary()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var st = _t;
        if (_t.Kind == TokenKind.Punct)
        {
            switch (_t.Text)
            {
                case "!" or "~" or "+" or "-":
                    {
                        string op = _t.Text;
                        Next();
                        var operand = ParseOperand();
                        return Fin(new UnaryExpression { Operator = op, Operand = operand }, st);
                    }

                case "++" or "--":
                    {
                        string op = _t.Text;
                        Next();
                        var operand = ParseOperand();
                        return Fin(new UpdateExpression { Operator = op, IsPrefix = true, Operand = operand }, st);
                    }

                case "<":
                    {
                        // <T>expr (arrow functions with type parameters were tried first)
                        Next();
                        var type = At("const") ? ConstAsType() : ParseType();
                        Expect(">");
                        var operand = ParseOperand();
                        return Fin(new TypeAssertionExpression { Type = type, Expression = operand }, st);
                    }
            }
        }
        else if (_t.Kind == TokenKind.Identifier && !_t.Escaped)
        {
            switch (_t.Text)
            {
                case "typeof" or "void" or "delete":
                    {
                        string op = _t.Text;
                        Next();
                        var operand = ParseOperand();
                        return Fin(new UnaryExpression { Operator = op, Operand = operand }, st);
                    }

                case "await" when _awaitKw:
                    {
                        Next();
                        var operand = ParseOperand();
                        return Fin(new AwaitExpression { Argument = operand }, st);
                    }
            }
        }

        var e = ParseLeftHandSide();
        if ((AtPunct("++") || AtPunct("--")) && !_t.NewlineBefore)
        {
            string op = _t.Text;
            Next();
            return Fin(new UpdateExpression { Operator = op, IsPrefix = false, Operand = e }, st);
        }

        return e;
    }

    // the operand of a prefix operator, one level further in
    private Expression ParseOperand()
    {
        Descend();
        try
        {
            return ParseUnary();
        }
        finally
        {
            _depth--;
        }
    }

    private TypeReferenceType ConstAsType()
    {
        var cs = _t;
        Next();
        return Fin(new TypeReferenceType { Name = Fin(new Identifier { Name = "const" }, cs) }, cs);
    }

    // ---------- left-hand side ----------

    private Expression ParseLeftHandSide() => ParseCallTail(ParseLeftHandSideStart(), allowCall: true, allowTypeArgs: true);

    private Expression ParseLeftHandSideNoTypeArgs() => ParseCallTail(ParseLeftHandSideStart(), allowCall: true, allowTypeArgs: false);

    private Expression ParseLeftHandSideStart() => At("new") ? ParseNew() : ParsePrimary();

    private Expression ParseNew()
    {
        DeepSource.Check();
        var st = _t;
        Next(); // new
        if (AtPunct("."))
        {
            Next();
            var prop = ParseIdentifierName();
            return Fin(new MetaProperty { Meta = "new", Property = prop.Name }, st);
        }

        Expression callee;
        if (At("new"))
        {
            Descend();
            callee = ParseNew();
            _depth--;
        }
        else
        {
            callee = ParsePrimary();
        }

        callee = ParseCallTail(callee, allowCall: false, allowTypeArgs: false);
        IReadOnlyList<TypeNode> targs = [];
        if (AtPunct("<") && AfterTypeList(_t) is { } next && CanFollowTypeArguments(next))
        {
            var ta = Try(() =>
            {
                var l = ParseTypeArguments();
                return CanFollowTypeArguments(_t) ? l : null;
            });
            if (ta is not null)
            {
                targs = ta;
            }
        }

        IReadOnlyList<Expression> args = [];
        bool has = false;
        if (AtPunct("("))
        {
            has = true;
            args = ParseArguments();
        }

        return Fin(new NewExpression { Callee = callee, TypeArguments = targs, Arguments = args, HasArguments = has }, st);
    }

    private static bool CanFollowTypeArguments(Token t) =>
        t.IsPunct("(") || t.Kind == TokenKind.Template || t.Kind == TokenKind.EOF || t.NewlineBefore ||
        (t.Kind == TokenKind.Punct && t.Text is ")" or "]" or "}" or "," or ";" or ":" or "=" or "==" or "===" or "!=" or "!==" or "&&" or "||" or "??" or "?" or "." or "?.");

    private Expression ParseCallTail(Expression e, bool allowCall, bool allowTypeArgs)
    {
        int outer = _chain;
        var result = ParseCallTailLinks(e, allowCall, allowTypeArgs);
        _chain = outer;
        return result;
    }

    private Expression ParseCallTailLinks(Expression e, bool allowCall, bool allowTypeArgs)
    {
        var st = _t;
        // spans start where the primary started
        var startSpan = e.Span;
        while (true)
        {
            Link();
            if (AtPunct("."))
            {
                Next();
                Expression prop = _t.Kind == TokenKind.PrivateName ? (Expression)ParsePrivateName() : ParseIdentifierName();
                e = FinAt(new MemberExpression { Object = e, Property = prop }, startSpan);
            }
            else if (AtPunct("?."))
            {
                if (!allowCall)
                {
                    Error("Invalid optional chain from new expression.", "TS1209");
                }

                Next();
                if (AtPunct("("))
                {
                    var args = ParseArguments();
                    e = FinAt(new CallExpression { Callee = e, Arguments = args, IsOptional = true }, startSpan);
                }
                else if (AtPunct("["))
                {
                    Next();
                    var idx = ParseExpressionAllowIn();
                    Expect("]");
                    e = FinAt(new ElementAccessExpression { Object = e, Index = idx, IsOptional = true }, startSpan);
                }
                else if (AtPunct("<"))
                {
                    var targs = ParseTypeArguments();
                    var args = ParseArguments();
                    e = FinAt(new CallExpression { Callee = e, TypeArguments = targs, Arguments = args, IsOptional = true }, startSpan);
                }
                else
                {
                    Expression prop = _t.Kind == TokenKind.PrivateName ? (Expression)ParsePrivateName() : ParseIdentifierName();
                    e = FinAt(new MemberExpression { Object = e, Property = prop, IsOptional = true }, startSpan);
                }
            }
            else if (AtPunct("!") && !_t.NewlineBefore)
            {
                Next();
                e = FinAt(new NonNullExpression { Expression = e }, startSpan);
            }
            else if (AtPunct("["))
            {
                Next();
                var idx = ParseExpressionAllowIn();
                Expect("]");
                e = FinAt(new ElementAccessExpression { Object = e, Index = idx }, startSpan);
            }
            else if (AtPunct("(") && allowCall)
            {
                var args = ParseArguments();
                e = FinAt(new CallExpression { Callee = e, Arguments = args }, startSpan);
            }
            else if (_t.Kind == TokenKind.Template)
            {
                var tpl = ParseTemplate();
                e = FinAt(new TaggedTemplateExpression { Tag = e, Template = tpl }, startSpan);
            }
            else if (AtPunct("<") && allowTypeArgs && AfterTypeList(_t) is { } next && (next.IsPunct("(") || CanFollowTypeArguments(next) && next.Text is not ("." or "?." or "<" or ">" or "+" or "-")))
            {
                var res = Try(() =>
                {
                    var l = ParseTypeArguments();
                    return CanFollowTypeArguments(_t) ? l : null;
                });
                if (res is null)
                {
                    break;
                }

                if (!AtPunct("(") && _t.Kind != TokenKind.Template)
                {
                    // `f<T>` with nothing to call: an instantiation expression
                    if (res.Count == 0)
                    {
                        Error("Type argument list cannot be empty.", "TS1099");
                    }

                    e = FinAt(new InstantiationExpression { Expression = e, TypeArguments = res }, startSpan);
                }
                else if (_t.Kind == TokenKind.Template)
                {
                    var tpl = ParseTemplate();
                    e = FinAt(new TaggedTemplateExpression { Tag = e, TypeArguments = res, Template = tpl }, startSpan);
                }
                else
                {
                    var args = ParseArguments();
                    e = FinAt(new CallExpression { Callee = e, TypeArguments = res, Arguments = args }, startSpan);
                }
            }
            else
            {
                break;
            }
        }

        _ = st;
        return e;
    }

    private List<Expression> ParseArguments()
    {
        Expect("(");
        var list = new List<Expression>();
        bool oldNoIn = _noIn;
        _noIn = false;
        while (!AtPunct(")") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            list.Add(ParseSpreadOrAssign());
            if (!Eat(",") && !AtPunct(")"))
            {
                Error("',' expected.");
                if (_t.Start == before || _t.NewlineBefore || AtPunct(";") || AtPunct("}"))
                {
                    break;
                }
            }
        }

        _noIn = oldNoIn;
        Expect(")");
        return list;
    }

    private Expression ParseSpreadOrAssign()
    {
        var st = _t;
        if (AtPunct("..."))
        {
            Next();
            var e = ParseAssign();
            return Fin(new SpreadElement { Expression = e }, st);
        }

        return ParseAssign();
    }

    // ---------- primary ----------

    private Expression ParsePrimary()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var st = _t;
        switch (_t.Kind)
        {
            case TokenKind.Number:
            case TokenKind.BigInt:
                return ParseNumberLiteral();
            case TokenKind.String:
                return ParseStringLiteral();
            case TokenKind.Template:
                return ParseTemplate();
            case TokenKind.PrivateName:
                Error("Private identifiers are only allowed in class bodies and may only be used as part of a class member declaration, property access, or on the left-hand-side of an 'in' expression.", "TS1451");
                Next();
                return Fin(new ErrorExpression(), st);
            case TokenKind.Punct:
                switch (_t.Text)
                {
                    case "(":
                        {
                            Next();
                            var inner = ParseExpressionAllowIn();
                            Expect(")");
                            return Fin(new ParenthesizedExpression { Expression = inner }, st);
                        }

                    case "[":
                        return ParseArrayLiteral();
                    case "{":
                        return ParseObjectLiteral();
                    case "/" or "/=":
                        {
                            _t = _lx.ScanRegex(_t);
                            var lit = new LiteralExpression { Kind = LiteralKind.Regex, Raw = _t.Text, Value = _t.Text };
                            Next();
                            return Fin(lit, st);
                        }

                    case "@":
                        {
                            var decs = ParseDecorators();
                            if (At("class"))
                            {
                                var ce = ParseClassExpression();
                                ce.Decorators = decs;
                                return ce;
                            }

                            Error("Expression expected.", "TS1109");
                            return Fin(new ErrorExpression(), st);
                        }
                }

                break;
            case TokenKind.Identifier:
                if (!_t.Escaped)
                {
                    switch (_t.Text)
                    {
                        case "this":
                            Next();
                            return Fin(new ThisExpression(), st);
                        case "super":
                            Next();
                            return Fin(new SuperExpression(), st);
                        case "null" or "true" or "false":
                            {
                                var k = _t.Text == "null" ? LiteralKind.Null : _t.Text == "true" ? LiteralKind.True : LiteralKind.False;
                                var lit = new LiteralExpression { Kind = k, Raw = _t.Text, Value = _t.Text };
                                Next();
                                return Fin(lit, st);
                            }

                        case "function":
                            return ParseFunctionExpression(st, false);
                        case "async" when Peek() is { NewlineBefore: false } p && p.Is("function"):
                            Next();
                            return ParseFunctionExpression(st, true);
                        case "class":
                            return ParseClassExpression();
                        case "import":
                            {
                                Next();
                                if (AtPunct("."))
                                {
                                    Next();
                                    var prop = ParseIdentifierName();
                                    return Fin(new MetaProperty { Meta = "import", Property = prop.Name }, st);
                                }

                                Expect("(");
                                var arg = ParseAssignAllowIn();
                                Expression? opts = null;
                                if (Eat(","))
                                {
                                    if (!AtPunct(")"))
                                    {
                                        opts = ParseAssignAllowIn();
                                        Eat(",");
                                    }
                                }

                                Expect(")");
                                return Fin(new ImportCall { Argument = arg, Options = opts }, st);
                            }
                    }
                }

                if (AtIdentifier)
                {
                    string name = _t.Text;
                    Next();
                    _refs.Add(name);
                    return Fin(new Identifier { Name = name }, st);
                }

                break;
        }

        Error(_t.Kind == TokenKind.EOF ? "Expression expected." : "Expression expected.", "TS1109");
        return Fin(new ErrorExpression(), st);
    }

    private FunctionExpression ParseFunctionExpression(Token st, bool isAsync)
    {
        Next(); // function
        bool gen = Eat("*");
        Identifier? name = AtIdentifier ? ParseIdentifier() : null;
        var tps = ParseTypeParametersOpt();
        var ps = ParseParameters();
        var ret = ParseReturnTypeOpt();
        Block body = AtPunct("{") ? ParseFunctionBody(isAsync, gen) : MissingBody();
        return Fin(new FunctionExpression { Name = name, TypeParameters = tps, Parameters = ps, ReturnType = ret, Body = body, IsAsync = isAsync, IsGenerator = gen }, st);
    }

    private Block MissingBody()
    {
        Error("'{' expected.");
        return new Block { Span = _t.Span };
    }

    private ClassExpression ParseClassExpression()
    {
        // `class extends class extends ...` comes back here without passing through an expression
        Descend();
        try
        {
            return ParseClassExpressionCore();
        }
        finally
        {
            _depth--;
        }
    }

    private ClassExpression ParseClassExpressionCore()
    {
        var st = _t;
        ParseClassCore(out var name, out var tps, out var ext, out var impls, out var members);
        return Fin(new ClassExpression { Name = name, TypeParameters = tps, Extends = ext, Implements = impls, Members = members }, st);
    }

    private TemplateExpression ParseTemplate()
    {
        var st = _t;
        var quasis = new List<TemplateElement>();
        var exprs = new List<Expression>();
        while (true)
        {
            quasis.Add(new TemplateElement { Cooked = _t.Text, Raw = _t.Raw ?? "" });
            if (_t.IsTemplateTail)
            {
                Next();
                break;
            }

            Next();
            exprs.Add(ParseExpressionAllowIn());
            if (!AtPunct("}"))
            {
                Error("'}' expected.");
                break;
            }

            _t = _lx.ScanTemplateContinuation(_t);
        }

        return Fin(new TemplateExpression { Quasis = quasis, Expressions = exprs }, st);
    }

    private ArrayLiteral ParseArrayLiteral()
    {
        var st = _t;
        Next();
        var els = new List<Expression?>();
        bool oldNoIn = _noIn;
        _noIn = false;
        while (!AtPunct("]") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            if (AtPunct(","))
            {
                Next();
                els.Add(null);
                continue;
            }

            els.Add(ParseSpreadOrAssign());
            if (!Eat(",") && !AtPunct("]"))
            {
                Error("',' expected.");
                if (_t.Start == before || _t.NewlineBefore || AtPunct(";") || AtPunct("}") || AtPunct(")"))
                {
                    break;
                }
            }
        }

        _noIn = oldNoIn;
        Expect("]");
        return Fin(new ArrayLiteral { Elements = els }, st);
    }

    private ObjectLiteral ParseObjectLiteral()
    {
        var st = _t;
        Expect("{");
        var props = new List<Node>();
        bool oldNoIn = _noIn;
        _noIn = false;
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            props.Add(ParseObjectMember());
            if (!Eat(",") && !AtPunct("}"))
            {
                Error("',' expected.");
                if (_t.Start == before || _t.NewlineBefore || AtPunct(";") || AtPunct(")"))
                {
                    break;
                }
            }
        }

        _noIn = oldNoIn;
        Expect("}");
        return Fin(new ObjectLiteral { Properties = props }, st);
    }

    private static bool EndsPropertyName(Token p) => p.IsPunct(",") || p.IsPunct(":") || p.IsPunct("(") || p.IsPunct("}") || p.IsPunct("=") || p.IsPunct("<");

    private Node ParseObjectMember()
    {
        var st = _t;
        var doc = DocOf(_t);
        if (AtPunct("..."))
        {
            Next();
            var e = ParseAssignAllowIn();
            return Fin(new SpreadElement { Expression = e }, st);
        }

        Modifiers mods = 0;
        bool gen = false;
        if (At("async") && Peek() is var ap && !ap.NewlineBefore && !EndsPropertyName(ap))
        {
            mods |= Modifiers.Async;
            Next();
        }

        if (AtPunct("*"))
        {
            gen = true;
            Next();
        }

        if ((At("get") || At("set")) && !EndsPropertyName(Peek()) && !gen && mods == 0)
        {
            bool isGet = At("get");
            Next();
            var gname = ParsePropertyName();
            var gps = ParseParameters();
            var gret = ParseReturnTypeOpt();
            var gbody = AtPunct("{") ? ParseFunctionBody(false, false) : MissingBody();
            return Fin(new AccessorDeclaration { JsDoc = doc, Name = gname, IsGetter = isGet, Parameters = gps, ReturnType = gret, Body = gbody }, st);
        }

        var nameTok = _t;
        var name = ParsePropertyName();
        if (AtPunct("(") || AtPunct("<"))
        {
            var tps = ParseTypeParametersOpt();
            var ps = ParseParameters();
            var ret = ParseReturnTypeOpt();
            var body = AtPunct("{") ? ParseFunctionBody((mods & Modifiers.Async) != 0, gen) : MissingBody();
            return Fin(new MethodDeclaration { JsDoc = doc, Modifiers = mods, Name = name, TypeParameters = tps, Parameters = ps, ReturnType = ret, Body = body, IsGenerator = gen }, st);
        }

        if (Eat(":"))
        {
            var v = ParseAssignAllowIn();
            return Fin(new PropertyAssignment { JsDoc = doc, Name = name, Value = v }, st);
        }

        // shorthand
        if (name is Identifier id && nameTok.Kind == TokenKind.Identifier)
        {
            if (Reserved.Contains(id.Name) && !nameTok.Escaped)
            {
                ErrorAt(id.Span, $"'{id.Name}' is a reserved word.", "TS1359");
            }

            _refs.Add(id.Name);
            Expression? init = null;
            if (Eat("="))
            {
                init = ParseAssignAllowIn();
            }

            return Fin(new ShorthandProperty { Name = id, Initializer = init }, st);
        }

        Error("':' expected.");
        return Fin(new PropertyAssignment { Name = name, Value = new ErrorExpression { Span = _t.Span } }, st);
    }
}
