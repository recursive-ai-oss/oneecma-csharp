namespace RecursiveAI.OneEcma.TypeScript.Syntax;

public sealed partial class Parser
{
    private List<Node> ParseClassBody()
    {
        var members = new List<Node>();
        if (!AtPunct("{"))
        {
            Error("'{' expected.");
            return members;
        }

        Next();
        bool oldNoIn = _noIn;
        _noIn = false;
        while (!AtPunct("}") && _t.Kind != TokenKind.EOF)
        {
            int before = _t.Start;
            if (AtPunct(";"))
            {
                Next();
                continue;
            }

            members.Add(ParseClassMember());
            if (_t.Start == before)
            {
                Next();
            }
        }

        _noIn = oldNoIn;
        Expect("}");
        return members;
    }

    private static readonly HashSet<string> MemberModifiers =
        ["public", "private", "protected", "readonly", "static", "abstract", "override", "declare", "async", "accessor"];

    /// <summary>The modifier already written that <paramref name="next"/> had to come before, if any.</summary>
    private static string? Precedes(Modifiers next, Modifiers seen)
    {
        var earlier = next switch
        {
            Modifiers.Public or Modifiers.Private or Modifiers.Protected => Modifiers.Static | Modifiers.Abstract | Modifiers.Override | Modifiers.Readonly | Modifiers.Accessor | Modifiers.Async,
            Modifiers.Static => Modifiers.Override | Modifiers.Readonly | Modifiers.Accessor | Modifiers.Async,
            Modifiers.Abstract => Modifiers.Override,
            Modifiers.Override => Modifiers.Readonly | Modifiers.Accessor | Modifiers.Async,
            _ => Modifiers.None,
        };
        var found = seen & earlier;
        return found == 0 ? null
            : found.HasFlag(Modifiers.Static) ? "static"
            : found.HasFlag(Modifiers.Abstract) ? "abstract"
            : found.HasFlag(Modifiers.Override) ? "override"
            : found.HasFlag(Modifiers.Readonly) ? "readonly"
            : found.HasFlag(Modifiers.Accessor) ? "accessor"
            : "async";
    }

    private bool IsModifierAhead()
    {
        var p = Peek();
        bool nameNext = p.Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Number or TokenKind.PrivateName || p.IsPunct("[") || p.IsPunct("*") || p.IsPunct("{") && At("static");
        if (!nameNext)
        {
            return false;
        }

        if ((At("async") || At("accessor")) && p.NewlineBefore)
        {
            return false;
        }

        return true;
    }

    private MemberNode ParseClassMember()
    {
        var st = _t;
        var doc = DocOf(_t);
        var decs = AtPunct("@") ? ParseDecorators() : [];
        Modifiers mods = 0;
        while (_t.Kind == TokenKind.Identifier && !_t.Escaped && MemberModifiers.Contains(_t.Text) && IsModifierAhead())
        {
            if (At("static") && Peek().IsPunct("{"))
            {
                break;
            }

            Modifiers m = _t.Text switch
            {
                "public" => Modifiers.Public,
                "private" => Modifiers.Private,
                "protected" => Modifiers.Protected,
                "readonly" => Modifiers.Readonly,
                "static" => Modifiers.Static,
                "abstract" => Modifiers.Abstract,
                "override" => Modifiers.Override,
                "declare" => Modifiers.Declare,
                "async" => Modifiers.Async,
                _ => Modifiers.Accessor,
            };
            if ((mods & m) != 0)
            {
                Error("Duplicate modifier.", "TS1030");
            }
            else if ((m & Modifiers.AccessMask) != 0 && (mods & Modifiers.AccessMask) != 0)
            {
                Error("Accessibility modifier already seen.", "TS1028");
            }

            if (Precedes(m, mods) is { } later)
            {
                Error($"'{_t.Text}' modifier must precede '{later}' modifier.", "TS1029");
            }

            mods |= m;
            Next();
        }

        MemberNode member;
        if (At("static") && Peek().IsPunct("{"))
        {
            Next();
            var body = ParseFunctionBody(false, false);
            member = new StaticBlock { Body = body };
            member.Modifiers = Modifiers.Static;
        }
        else if (AtPunct("[") && IsIndexSignatureStart())
        {
            member = ParseIndexSignatureCore();
            ConsumeSemicolon();
        }
        else if ((At("get") || At("set")) && StartsPropertyName(Peek()) && !Peek().IsPunct("*"))
        {
            bool isGet = At("get");
            Next();
            var name = ParsePropertyName(inClass: true);
            var ps = ParseParameters();
            var ret = ParseReturnTypeOpt();
            Block? body = null;
            if (AtPunct("{"))
            {
                body = ParseFunctionBody(false, false);
            }
            else
            {
                ConsumeSemicolon();
            }

            member = new AccessorDeclaration { Name = name, IsGetter = isGet, Parameters = ps, ReturnType = ret, Body = body };
        }
        else
        {
            bool gen = Eat("*");
            var name = ParsePropertyName(inClass: true);
            if (name is Identifier { Name: "constructor" } && AtPunct("(") && !gen)
            {
                var ps = ParseParameters();
                Block? body = null;
                if (AtPunct("{"))
                {
                    body = ParseFunctionBody(false, false);
                }
                else
                {
                    ConsumeSemicolon();
                }

                member = new ConstructorDeclaration { Parameters = ps, Body = body };
            }
            else
            {
                bool opt = false, definite = false;
                if (AtPunct("?"))
                {
                    opt = true;
                    Next();
                }
                else if (AtPunct("!"))
                {
                    definite = true;
                    Next();
                }

                if (AtPunct("(") || AtPunct("<"))
                {
                    var tps = ParseTypeParametersOpt();
                    var ps = ParseParameters();
                    var ret = ParseReturnTypeOpt();
                    Block? body = null;
                    if (AtPunct("{"))
                    {
                        body = ParseFunctionBody((mods & Modifiers.Async) != 0, gen);
                    }
                    else
                    {
                        ConsumeSemicolon();
                    }

                    member = new MethodDeclaration { Name = name, IsOptional = opt, TypeParameters = tps, Parameters = ps, ReturnType = ret, Body = body, IsGenerator = gen };
                }
                else
                {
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

                    ConsumeSemicolon();
                    member = new PropertyDeclaration { Name = name, IsOptional = opt, IsDefinite = definite, Type = type, Initializer = init };
                }
            }
        }

        member.JsDoc = doc;
        member.Decorators = decs;
        member.Modifiers |= mods;
        return Fin(member, st);
    }
}
