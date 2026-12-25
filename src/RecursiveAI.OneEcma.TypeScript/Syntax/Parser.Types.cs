namespace RecursiveAI.OneEcma.TypeScript.Syntax;

public sealed partial class Parser
{
    // ---------- type parameters / arguments ----------

    private List<TypeParameter> ParseTypeParametersOpt()
    {
        if (!AtPunct("<"))
        {
            return [];
        }

        Next();
        var list = new List<TypeParameter>();
        while (!AtPunct(">") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            list.Add(ParseTypeParameter());
            if (!Eat(",") && !AtPunct(">"))
            {
                Error("',' expected.");
                if (_t.Start == before)
                {
                    break;
                }

                break;
            }
        }

        if (list.Count == 0)
        {
            Error("Type parameter declaration expected.", "TS1098");
        }

        Expect(">");
        return list;
    }

    private TypeParameter ParseTypeParameter()
    {
        var st = _t;
        bool isConst = false;
        string? variance = null;
        while ((At("const") || At("in") || At("out")) && Peek().Kind == TokenKind.Identifier)
        {
            if (At("const"))
            {
                isConst = true;
            }
            else
            {
                variance = variance is null ? _t.Text : variance + " " + _t.Text;
            }

            Next();
        }

        var name = ParseIdentifier();
        TypeNode? constraint = null, def = null;
        if (Eat("extends"))
        {
            constraint = ParseType();
        }

        if (Eat("="))
        {
            def = ParseType();
        }

        return Fin(new TypeParameter { Name = name, Constraint = constraint, Default = def, IsConst = isConst, Variance = variance }, st);
    }

    private List<TypeNode> ParseTypeArguments()
    {
        Expect("<");
        var list = new List<TypeNode>();
        while (!AtPunct(">") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            list.Add(ParseType());
            if (!Eat(",") && !AtPunct(">"))
            {
                Error("',' expected.");
                if (_t.Start == before)
                {
                    break;
                }

                break;
            }
        }

        Expect(">");
        return list;
    }

    // ---------- parameters ----------

    private List<Parameter> ParseParameters()
    {
        var list = new List<Parameter>();
        if (!AtPunct("("))
        {
            Error("'(' expected.");
            return list;
        }

        Next();
        bool oldNoIn = _noIn;
        _noIn = false;
        while (!AtPunct(")") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            list.Add(ParseParameter());
            if (!Eat(",") && !AtPunct(")"))
            {
                Error("',' expected.");
                if (_t.Start == before || !AtIdentifier)
                {
                    break;
                }
            }
        }

        _noIn = oldNoIn;
        Expect(")");
        return list;
    }

    private static readonly HashSet<string> ParamModifiers = ["public", "private", "protected", "readonly", "override"];

    private Parameter ParseParameter()
    {
        var st = _t;
        var doc = DocOf(_t);
        var decs = AtPunct("@") ? ParseDecorators() : [];
        Modifiers mods = 0;
        while (_t.Kind == TokenKind.Identifier && ParamModifiers.Contains(_t.Text))
        {
            var p = Peek();
            if (!(p.Kind == TokenKind.Identifier || p.IsPunct("{") || p.IsPunct("[")))
            {
                break;
            }

            mods |= _t.Text switch
            {
                "public" => Modifiers.Public,
                "private" => Modifiers.Private,
                "protected" => Modifiers.Protected,
                "readonly" => Modifiers.Readonly,
                _ => Modifiers.Override,
            };
            Next();
        }

        if ((mods & (Modifiers.AccessMask | Modifiers.Readonly)) != 0)
        {
            Supported(LanguageFeature.ParameterProperty, "parameter property", st.Span);
        }

        bool rest = Eat("...");
        Expression name;
        if (At("this"))
        {
            var ts = _t;
            Next();
            name = Fin(new Identifier { Name = "this" }, ts);
        }
        else
        {
            name = ParseBindingTarget();
        }

        bool opt = false;
        if (AtPunct("?"))
        {
            opt = true;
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
            init = ParseAssignAllowIn();
        }

        return Fin(new Parameter { JsDoc = doc, Decorators = decs, Modifiers = mods, Name = name, IsOptional = opt, IsRest = rest, Type = type, Initializer = init }, st);
    }

    private TypeNode? ParseReturnTypeOpt()
    {
        if (AtPunct(":"))
        {
            Next();
            return ParseTypeOrPredicate(false);
        }

        return null;
    }

    private TypeNode ParseTypeOrPredicate(bool noCond)
    {
        var st = _t;
        if (At("asserts") && Peek() is { NewlineBefore: false } p && (p.Kind == TokenKind.Identifier))
        {
            Next();
            var name = At("this") ? ThisAsIdentifier() : ParseIdentifier();
            TypeNode? t = null;
            if (At("is") && !_t.NewlineBefore)
            {
                Next();
                t = ParseType();
            }

            return Fin(new TypePredicate { IsAsserts = true, ParameterName = name, Type = t }, st);
        }

        if (_t.Kind == TokenKind.Identifier && (AtIdentifier || At("this")) && Peek() is { NewlineBefore: false } q && q.Is("is"))
        {
            var name = At("this") ? ThisAsIdentifier() : ParseIdentifier();
            Next(); // is
            var t = ParseType();
            return Fin(new TypePredicate { ParameterName = name, Type = t }, st);
        }

        return ParseType(noCond);
    }

    private Identifier ThisAsIdentifier()
    {
        var st = _t;
        Next();
        return Fin(new Identifier { Name = "this" }, st);
    }

    // ---------- types ----------

    private TypeNode ParseType(bool noCond = false)
    {
        Descend();

        try
        {
            var st = _t;
            if (At("new") || (At("abstract") && Peek().Is("new")))
            {
                return ParseFunctionType(st, true);
            }

            if (AtPunct("<") || (AtPunct("(") && IsStartOfFunctionType()))
            {
                return ParseFunctionType(st, false);
            }

            var check = ParseUnionType();
            if (!noCond && At("extends") && !_t.NewlineBefore)
            {
                Next();
                var ext = ParseType(noCond: true);
                Expect("?");
                var tt = ParseType();
                Expect(":");
                var ft = ParseType();
                return Fin(new ConditionalType { CheckType = check, ExtendsType = ext, TrueType = tt, FalseType = ft }, st);
            }

            return check;
        }
        finally
        {
            _depth--;
        }
    }

    private bool IsStartOfFunctionType()
    {
        var m = MarkState();
        try
        {
            _suppress++;
            Next(); // (
            if (AtPunct(")") || AtPunct("..."))
            {
                return true;
            }

            if (_t.Kind == TokenKind.Identifier && (AtIdentifier || At("this")))
            {
                Next();
                if (AtPunct(":") || AtPunct(",") || AtPunct("?") || AtPunct("="))
                {
                    return true;
                }

                if (AtPunct(")"))
                {
                    Next();
                    return AtPunct("=>");
                }

                return false;
            }

            if (AtPunct("{") || AtPunct("["))
            {
                ParseBindingTarget();
                if (_specFailed)
                {
                    return false;
                }

                if (AtPunct(":") || AtPunct(",") || AtPunct("?") || AtPunct("="))
                {
                    return true;
                }

                if (AtPunct(")"))
                {
                    Next();
                    return AtPunct("=>");
                }
            }

            return false;
        }
        finally
        {
            _suppress--;
            Reset(m);
        }
    }

    private FunctionType ParseFunctionType(Token st, bool isCtor)
    {
        bool isAbstract = false;
        if (isCtor)
        {
            if (Eat("abstract"))
            {
                isAbstract = true;
            }

            Expect("new");
        }

        var tps = ParseTypeParametersOpt();
        var ps = ParseParameters();
        Expect("=>");
        var ret = ParseTypeOrPredicate(false);
        return Fin(new FunctionType { TypeParameters = tps, Parameters = ps, ReturnType = ret, IsConstructor = isCtor, IsAbstract = isAbstract }, st);
    }

    private TypeNode ParseUnionType()
    {
        var st = _t;
        bool lead = AtPunct("|");
        if (lead)
        {
            Next();
        }

        var first = ParseIntersectionType();
        if (!AtPunct("|"))
        {
            return first;
        }

        var types = new List<TypeNode> { first };
        while (Eat("|"))
        {
            types.Add(ParseIntersectionType());
        }

        return Fin(new UnionType { Types = types }, st);
    }

    private TypeNode ParseIntersectionType()
    {
        var st = _t;
        if (AtPunct("&"))
        {
            Next();
        }

        var first = ParseTypeOperator();
        if (!AtPunct("&"))
        {
            return first;
        }

        var types = new List<TypeNode> { first };
        while (Eat("&"))
        {
            types.Add(ParseTypeOperator());
        }

        return Fin(new IntersectionType { Types = types }, st);
    }

    private TypeNode ParseTypeOperator()
    {
        DeepSource.Check();
        var st = _t;
        if (At("keyof") || At("unique") || At("readonly"))
        {
            var p = Peek();
            if (p.Kind == TokenKind.Identifier || p.IsPunct("(") || p.IsPunct("[") || p.IsPunct("{") || p.Kind == TokenKind.String || p.Kind == TokenKind.Number)
            {
                string op = _t.Text;
                Next();
                Descend();
                var t = ParseTypeOperator();
                _depth--;
                return Fin(new TypeOperator { Operator = op, Type = t }, st);
            }
        }

        if (At("infer") && Peek().Kind == TokenKind.Identifier)
        {
            Supported(LanguageFeature.InferType, "'infer' in a conditional type", st.Span);
            Next();
            var tpst = _t;
            var name = ParseIdentifier();
            TypeNode? constraint = null;
            if (At("extends"))
            {
                var m = MarkState();
                _suppress++;
                _specFailed = false;
                Next();
                var c = ParseType(noCond: true);
                bool bad = _specFailed;
                _suppress--;
                if (!bad && !AtPunct("?"))
                {
                    _specFailed = m.SpecFailed;
                    constraint = c;
                }
                else
                {
                    Reset(m);
                }
            }

            return Fin(new InferType { TypeParameter = Fin(new TypeParameter { Name = name, Constraint = constraint }, tpst) }, st);
        }

        return ParsePostfixType();
    }

    private TypeNode ParsePostfixType()
    {
        var st = _t;
        var t = ParsePrimaryType();
        int suffixes = 0;
        while (AtPunct("[") && !_t.NewlineBefore)
        {
            // each suffix wraps the type before it
            Descend();
            suffixes++;
            Next();
            if (AtPunct("]"))
            {
                Next();
                t = Fin(new ArrayType { ElementType = t }, st);
            }
            else
            {
                var idx = ParseType();
                Expect("]");
                t = Fin(new IndexedAccessType { ObjectType = t, IndexType = idx }, st);
            }
        }

        _depth -= suffixes;
        return t;
    }

    private static readonly HashSet<string> KeywordTypes =
        ["any", "unknown", "never", "void", "string", "number", "boolean", "bigint", "symbol", "object", "undefined", "null", "intrinsic"];

    private TypeNode ParsePrimaryType()
    {
        var st = _t;
        switch (_t.Kind)
        {
            case TokenKind.String:
                return Fin(new LiteralType { Literal = ParseStringLiteral() }, st);
            case TokenKind.Number:
            case TokenKind.BigInt:
                return Fin(new LiteralType { Literal = ParseNumberLiteral() }, st);
            case TokenKind.Template:
                return ParseTemplateLiteralType();
            case TokenKind.Punct:
                switch (_t.Text)
                {
                    case "(":
                        {
                            Next();
                            var inner = ParseType();
                            Expect(")");
                            return Fin(new ParenthesizedType { Type = inner }, st);
                        }

                    case "[":
                        return ParseTupleType();
                    case "{":
                        return IsStartOfMappedType() ? ParseMappedType() : ParseTypeLiteral();
                    case "-":
                        if (Peek().Kind is TokenKind.Number or TokenKind.BigInt)
                        {
                            Next();
                            var num = ParseNumberLiteral();
                            var neg = Fin(new UnaryExpression { Operator = "-", Operand = num }, st);
                            return Fin(new LiteralType { Literal = neg }, st);
                        }

                        break;
                }

                break;
            case TokenKind.Identifier:
                if (At("true") || At("false"))
                {
                    var lit = new LiteralExpression { Kind = At("true") ? LiteralKind.True : LiteralKind.False, Raw = _t.Text, Value = _t.Text };
                    Next();
                    return Fin(new LiteralType { Literal = Fin(lit, st) }, st);
                }

                if (At("this"))
                {
                    Next();
                    return Fin(new KeywordType { Keyword = "this" }, st);
                }

                if (At("typeof"))
                {
                    Next();
                    if (At("import"))
                    {
                        return ParseImportType(st, typeOf: true);
                    }

                    var n = ParseEntityName();
                    IReadOnlyList<TypeNode> args = [];
                    if (AtPunct("<") && !_t.NewlineBefore)
                    {
                        args = ParseTypeArguments();
                    }

                    return Fin(new TypeQuery { Name = n, TypeArguments = args }, st);
                }

                if (At("import"))
                {
                    return ParseImportType(st);
                }

                if (KeywordTypes.Contains(_t.Text) && !Peek().IsPunct("."))
                {
                    string kw = _t.Text;
                    Next();
                    return Fin(new KeywordType { Keyword = kw }, st);
                }

                if (AtIdentifier)
                {
                    var name = ParseEntityName();
                    IReadOnlyList<TypeNode> args = [];
                    if (AtPunct("<") && !_t.NewlineBefore)
                    {
                        args = ParseTypeArguments();
                    }

                    return Fin(new TypeReferenceType { Name = name, TypeArguments = args }, st);
                }

                break;
        }

        Error("Type expected.", "TS1110");
        return Fin(new ErrorType(), st);
    }

    private Expression ParseEntityName()
    {
        int outer = _chain;
        var result = ParseEntityNameLinks();
        _chain = outer;
        return result;
    }

    private Expression ParseEntityNameLinks()
    {
        var st = _t;
        Expression e = At("this") ? ThisAsIdentifier() : ParseIdentifier(); // `typeof this.x`
        while (AtPunct("."))
        {
            Next();
            Link();
            var r = ParseIdentifierName();
            e = Fin(new QualifiedName { Left = e, Right = r }, st);
        }

        return e;
    }

    private ImportType ParseImportType(Token st, bool typeOf = false)
    {
        Next(); // import
        Expect("(");
        string arg = _t.Kind == TokenKind.String ? _t.Text : "";
        if (_t.Kind != TokenKind.String)
        {
            Error("String literal expected.", "TS1141");
        }
        else
        {
            Next();
        }

        Expect(")");
        Expression? q = null;
        if (Eat("."))
        {
            // any name may follow, `default` included
            var first = _t;
            q = ParseIdentifierName();
            while (Eat("."))
            {
                Link();
                var next = ParseIdentifierName();
                q = Fin(new QualifiedName { Left = q, Right = next }, first);
            }
        }

        IReadOnlyList<TypeNode> args = [];
        if (AtPunct("<"))
        {
            args = ParseTypeArguments();
        }

        return Fin(new ImportType { Argument = arg, Qualifier = q, TypeArguments = args, IsTypeOf = typeOf }, st);
    }

    private TemplateLiteralType ParseTemplateLiteralType()
    {
        var st = _t;
        var texts = new List<string>();
        var types = new List<TypeNode>();
        Supported(LanguageFeature.TemplateLiteralType, "template literal type", st.Span);
        while (true)
        {
            texts.Add(_t.Text ?? "");
            if (_t.IsTemplateTail)
            {
                Next();
                break;
            }

            Next();
            types.Add(ParseType());
            if (!AtPunct("}"))
            {
                Error("'}' expected.");
                break;
            }

            _t = _lx.ScanTemplateContinuation(_t);
        }

        return Fin(new TemplateLiteralType { Texts = texts, Types = types }, st);
    }

    private TupleType ParseTupleType()
    {
        var st = _t;
        Next();
        var els = new List<TupleElement>();
        while (!AtPunct("]") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            var es = _t;
            bool rest = Eat("...");
            Identifier? label = null;
            bool opt = false;
            if (_t.Kind == TokenKind.Identifier)
            {
                var m = MarkState();
                var id = ParseIdentifierName();
                if (AtPunct(":"))
                {
                    label = id;
                    Next();
                }
                else if (AtPunct("?") && Peek().IsPunct(":"))
                {
                    label = id;
                    opt = true;
                    Next();
                    Next();
                }
                else
                {
                    Reset(m);
                }
            }

            var t = ParseType();
            if (label is null && AtPunct("?"))
            {
                opt = true;
                Next();
            }

            els.Add(Fin(new TupleElement { Label = label, Type = t, IsOptional = opt, IsRest = rest }, es));
            if (!Eat(",") && !AtPunct("]"))
            {
                Error("',' expected.");
                if (_t.Start == before)
                {
                    break;
                }

                break;
            }
        }

        Expect("]");
        return Fin(new TupleType { Elements = els }, st);
    }

    private bool IsStartOfMappedType()
    {
        var m = MarkState();
        try
        {
            _suppress++;
            Next(); // {
            if (AtPunct("+") || AtPunct("-"))
            {
                Next();
                return At("readonly");
            }

            if (At("readonly"))
            {
                Next();
            }

            if (!AtPunct("["))
            {
                return false;
            }

            Next();
            if (_t.Kind != TokenKind.Identifier)
            {
                return false;
            }

            Next();
            return At("in");
        }
        finally
        {
            _suppress--;
            Reset(m);
        }
    }

    private MappedType ParseMappedType()
    {
        var st = _t;
        Next(); // {
        string? ro = null;
        if (AtPunct("+") || AtPunct("-"))
        {
            ro = _t.Text;
            Next();
            Expect("readonly");
            ro += "readonly";
        }
        else if (Eat("readonly"))
        {
            ro = "readonly";
        }

        Expect("[");
        var ps = _t;
        var name = ParseIdentifier();
        Expect("in");
        var constraint = ParseType();
        var param = Fin(new TypeParameter { Name = name, Constraint = constraint }, ps);
        TypeNode? nameType = null;
        if (At("as"))
        {
            Supported(LanguageFeature.MappedKeyRemapping, "mapped type with 'as' key remapping", _t.Span);
            Next();
            nameType = ParseType();
        }

        Expect("]");
        string? opt = null;
        if (AtPunct("+") || AtPunct("-"))
        {
            opt = _t.Text + "?";
            Next();
            Expect("?");
        }
        else if (AtPunct("?"))
        {
            opt = "?";
            Next();
        }

        TypeNode? type = null;
        if (Eat(":"))
        {
            type = ParseType();
        }

        if (AtPunct(";") || AtPunct(","))
        {
            Next();
        }

        Expect("}");
        return Fin(new MappedType { ReadonlyModifier = ro, Parameter = param, NameType = nameType, OptionalModifier = opt, Type = type }, st);
    }

    private TypeLiteral ParseTypeLiteral()
    {
        var st = _t;
        var members = ParseTypeMembers();
        return Fin(new TypeLiteral { Members = members }, st);
    }

    private List<MemberNode> ParseTypeMembers()
    {
        var list = new List<MemberNode>();
        Expect("{");
        bool oldNoIn = _noIn;
        _noIn = false;
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            list.Add(ParseTypeMember());
            if (AtPunct(";") || AtPunct(","))
            {
                Next();
            }
            else if (!AtPunct("}") && !_t.NewlineBefore)
            {
                Error("';' expected.");
            }

            // a member that took no token would be parsed again for ever, on this line or the next
            if (_t.Start == before && !AtPunct("}"))
            {
                Next();
            }
        }

        _noIn = oldNoIn;
        Expect("}");
        return list;
    }

    private static bool StartsPropertyName(Token p) =>
        p.Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Number or TokenKind.PrivateName || p.IsPunct("[") || p.IsPunct("*");

    private MemberNode ParseTypeMember()
    {
        var st = _t;
        var doc = DocOf(_t);
        Modifiers mods = 0;
        if (At("readonly") && StartsPropertyName(Peek()))
        {
            mods |= Modifiers.Readonly;
            Next();
        }

        MemberNode m;
        if (AtPunct("(") || AtPunct("<"))
        {
            var tps = ParseTypeParametersOpt();
            var ps = ParseParameters();
            var ret = ParseReturnTypeOpt();
            m = new CallSignature { TypeParameters = tps, Parameters = ps, ReturnType = ret };
        }
        else if (At("new") && (Peek().IsPunct("(") || Peek().IsPunct("<")))
        {
            Next();
            var tps = ParseTypeParametersOpt();
            var ps = ParseParameters();
            var ret = ParseReturnTypeOpt();
            m = new CallSignature { IsConstruct = true, TypeParameters = tps, Parameters = ps, ReturnType = ret };
        }
        else if (AtPunct("[") && IsIndexSignatureStart())
        {
            m = ParseIndexSignatureCore();
        }
        else
        {
            var kind = MethodKind.Method;
            if ((At("get") || At("set")) && StartsPropertyName(Peek()) && !Peek().IsPunct("*"))
            {
                kind = At("get") ? MethodKind.Get : MethodKind.Set;
                Next();
            }

            var name = ParsePropertyName();
            bool opt = false;
            if (AtPunct("?"))
            {
                opt = true;
                Next();
            }

            if (AtPunct("(") || AtPunct("<"))
            {
                var tps = ParseTypeParametersOpt();
                var ps = ParseParameters();
                var ret = ParseReturnTypeOpt();
                m = new MethodSignature { Name = name, Kind = kind, IsOptional = opt, TypeParameters = tps, Parameters = ps, ReturnType = ret };
            }
            else
            {
                TypeNode? type = null;
                if (Eat(":"))
                {
                    type = ParseType();
                }

                m = new PropertySignature { Name = name, IsOptional = opt, Type = type };
            }
        }

        m.JsDoc = doc;
        m.Modifiers = mods;
        return Fin(m, st);
    }

    private bool IsIndexSignatureStart()
    {
        // [ identifier :
        var m = MarkState();
        try
        {
            _suppress++;
            Next();
            if (_t.Kind != TokenKind.Identifier)
            {
                return false;
            }

            Next();
            return AtPunct(":");
        }
        finally
        {
            _suppress--;
            Reset(m);
        }
    }

    private IndexSignature ParseIndexSignatureCore()
    {
        Expect("[");
        var ps = _t;
        var name = ParseIdentifier();
        Expect(":");
        var keyType = ParseType();
        Expect("]");
        var p = Fin(new Parameter { Name = name, Type = keyType }, ps);
        TypeNode? type = null;
        if (Eat(":"))
        {
            type = ParseType();
        }

        return new IndexSignature { Parameters = [p], Type = type };
    }

    // ---------- property names / numbers ----------

    private Node ParsePropertyName(bool inClass = false)
    {
        var st = _t;
        switch (_t.Kind)
        {
            case TokenKind.Identifier:
                return ParseIdentifierName();
            case TokenKind.String:
                return ParseStringLiteral();
            case TokenKind.Number:
            case TokenKind.BigInt:
                return ParseNumberLiteral();
            case TokenKind.PrivateName:
                if (!inClass)
                {
                    Error("Private identifiers are not allowed outside class bodies.", "TS18016");
                }

                return ParsePrivateName();
        }

        if (AtPunct("["))
        {
            Next();
            var e = ParseAssignAllowIn();
            Expect("]");
            return Fin(new ComputedPropertyName { Expression = e }, st);
        }

        Error("Property name expected.", "TS1003");
        return Fin(new Identifier { Name = "" }, st);
    }

    private LiteralExpression ParseNumberLiteral()
    {
        var st = _t;
        string raw = _t.Text;
        var lit = new LiteralExpression { Kind = _t.Kind == TokenKind.BigInt ? LiteralKind.BigInt : LiteralKind.Number, Raw = raw, Value = raw };
        if (lit.Kind == LiteralKind.Number)
        {
            lit.Number = ParseNumberValue(raw);
        }

        Next();
        return Fin(lit, st);
    }

    private static double ParseNumberValue(string raw)
    {
        string s = raw.Replace("_", "", StringComparison.Ordinal);
        try
        {
            if (s.Length > 2 && s[0] == '0')
            {
                char k = char.ToLowerInvariant(s[1]);
                int radix = k switch { 'x' => 16, 'o' => 8, 'b' => 2, _ => 0 };
                if (radix != 0)
                {
                    double v = 0;
                    foreach (char c in s.AsSpan(2))
                    {
                        v = (v * radix) + Convert.ToInt32(c.ToString(), 16);
                    }

                    return v;
                }
            }

            return double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return double.NaN;
        }
    }
}
