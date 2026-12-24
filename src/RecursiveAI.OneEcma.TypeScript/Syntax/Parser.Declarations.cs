namespace RecursiveAI.OneEcma.TypeScript.Syntax;

// Namespaces, module blocks, import aliases and the lookahead for `using`.
public sealed partial class Parser
{
    private const int MaxNameParts = 100;

    /// <summary>Inside a declaration file or a <c>declare</c> block, where every declaration is ambient.</summary>
    private bool _ambient;

    private bool _hasNamespaces;

    /// <summary><c>using x</c> declares only when a name follows on the same line; otherwise <c>using</c> is an identifier.</summary>
    private bool AtUsing() => At("using") && PeekIsNameOnSameLine() && !Peek().Is("in") && !Peek().Is("of") && !Peek().Is("instanceof");

    private bool AtAwaitUsing()
    {
        if (!At("await") || Peek() is not { NewlineBefore: false } next || !next.Is("using"))
        {
            return false;
        }

        var mark = MarkState();
        Next();
        var after = Peek();
        bool yes = after.Kind == TokenKind.Identifier && !after.NewlineBefore && !after.Is("in") && !after.Is("instanceof");
        Reset(mark);
        return yes;
    }

    private NamespaceDeclaration ParseNamespace(Token st, Modifiers mods)
    {
        bool global = At("global");
        bool isModule = At("module");
        string construct = global ? "declare global" : isModule ? "'module' block (namespace)" : "'namespace'";
        Supported(global ? LanguageFeature.GlobalAugmentation : isModule ? LanguageFeature.ModuleBlock : LanguageFeature.Namespace, construct, st.Span);
        _hasNamespaces = true;
        Next();
        if (global)
        {
            return new NamespaceDeclaration { IsGlobalAugmentation = true, Body = ParseNamespaceBody(ambient: true) };
        }

        if (_t.Kind == TokenKind.String)
        {
            var quoted = ParseStringLiteral();
            if (AtPunct("{"))
            {
                return new NamespaceDeclaration { ModuleName = quoted, Body = ParseNamespaceBody(ambient: true) };
            }

            ConsumeSemicolon();
            return new NamespaceDeclaration { ModuleName = quoted };
        }

        var names = new List<(Identifier Name, Token At)>();
        do
        {
            var at = _t;
            names.Add((ParseIdentifier(), at));
        }
        while (names.Count < MaxNameParts && Eat("."));

        bool ambient = _ambient || (mods & Modifiers.Declare) != 0;

        // each part after the first is a level of the tree
        int outer = _chain;
        for (int i = 1; i < names.Count; i++)
        {
            Link();
        }

        var body = ParseNamespaceBody(ambient);
        _chain = outer;
        var result = new NamespaceDeclaration { Name = names[^1].Name, Body = body };
        for (int i = names.Count - 1; i > 0; i--)
        {
            result.Modifiers = Modifiers.Export | (ambient ? Modifiers.Declare : 0);
            FinAt(result, names[i].At.Span);
            result = new NamespaceDeclaration { Name = names[i - 1].Name, Body = [result] };
        }

        return result;
    }

    private List<Statement> ParseNamespaceBody(bool ambient)
    {
        Descend();

        bool oldAmbient = _ambient, oldAwait = _awaitKw;
        _ambient |= ambient;
        _awaitKw = false;
        try
        {
            Expect("{");
            var list = ParseStatementsUntilBrace();
            Expect("}");
            return list;
        }
        finally
        {
            _ambient = oldAmbient;
            _awaitKw = oldAwait;
            _depth--;
        }
    }

    /// <summary>The rest of <c>import x = ...</c>, with the current token at <c>=</c>.</summary>
    private ImportAliasDeclaration ParseImportAlias(Token st, Identifier name, bool typeOnly)
    {
        Supported(LanguageFeature.ImportAlias, "'import x = ...' (import alias / require)", st.Span);
        Next(); // =
        var alias = new ImportAliasDeclaration { Name = name, IsTypeOnly = typeOnly };
        if (At("require") && Peek().IsPunct("("))
        {
            Next();
            Next();
            if (_t.Kind == TokenKind.String)
            {
                alias.ModuleSpecifier = ParseStringLiteral();
            }
            else
            {
                Error("String literal expected.", "TS1141");
            }

            Expect(")");
        }
        else
        {
            Expression reference = ParseIdentifier();
            var start = reference.Span;
            for (int parts = 0; parts < MaxNameParts && Eat("."); parts++)
            {
                reference = FinAt(new QualifiedName { Left = reference, Right = ParseIdentifierName() }, start);
            }

            alias.Reference = reference;
            var first = reference;
            while (first is QualifiedName q)
            {
                first = q.Left;
            }

            _refs.Add(((Identifier)first).Name);
        }

        ConsumeSemicolon();
        _hasNamespaces = true;
        if (_ambient)
        {
            alias.Modifiers |= Modifiers.Declare;
        }

        return Fin(alias, st);
    }
}
