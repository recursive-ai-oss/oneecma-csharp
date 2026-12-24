namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>
/// The grammar errors TypeScript reports on source that still parses into a tree: misplaced modifiers, declarations that are
/// wrong in an ambient or strict context, jumps with no target, malformed parameter lists and accessors. Codes and messages are
/// the reference compiler's.
/// </summary>
internal sealed class GrammarChecks
{
    private sealed record Label(string Name, bool IsLoop);

    /// <summary>What surrounds the node being visited.</summary>
    private readonly record struct Context(bool Ambient, bool InFunction, bool Async, bool InLoop, bool InSwitch, int Labels, int FunctionLabels, bool OuterTargets, bool TopLevel);

    private readonly SourceFileNode _file;
    private readonly IReadOnlyCollection<string> _links;
    private readonly IReadOnlyCollection<string> _transients;
    private readonly List<TypeScriptDiagnostic> _diagnostics = [];
    private readonly List<Label> _labels = [];
    private readonly bool _isModule;

    private GrammarChecks(SourceFileNode file, IReadOnlyCollection<string> links, IReadOnlyCollection<string> transients)
    {
        _file = file;
        _links = links;
        _transients = transients;
        _isModule = file.Statements.Any(s => s is ImportDeclaration or ExportNamedDeclaration or ExportAllDeclaration or ExportDefaultExpression or ExportAssignment || s is Declaration { IsExported: true });
    }

    public static List<TypeScriptDiagnostic> Run(SourceFileNode file, IReadOnlyCollection<string> links, IReadOnlyCollection<string> transients)
    {
        var checks = new GrammarChecks(file, links, transients);
        var context = new Context(SourceFileNode.IsDeclarationPath(file.File.Path), false, false, false, false, 0, 0, false, true);
        foreach (var s in file.Statements)
        {
            checks.Visit(s, context);
        }

        return checks._diagnostics;
    }

    private void Report(string code, string message, Node at) => _diagnostics.Add(new TypeScriptDiagnostic(code, message, at.Span));

    private static bool IsUseStrictReserved(string name) =>
        name is "implements" or "interface" or "let" or "package" or "private" or "protected" or "public" or "static" or "yield";

    private void CheckBinding(Identifier? id, Context c)
    {
        if (id is null || c.Ambient)
        {
            return;
        }

        if (id.Name is "eval" or "arguments")
        {
            Report("TS1100", $"Invalid use of '{id.Name}' in strict mode.", id);
        }
        else if (IsUseStrictReserved(id.Name))
        {
            Report("TS1212", $"Identifier expected. '{id.Name}' is a reserved word in strict mode.", id);
        }
        else if (id.Name == "await")
        {
            if (c.Async)
            {
                Report("TS1359", "Identifier expected. 'await' is a reserved word that cannot be used here.", id);
            }
            else if (_isModule && !c.InFunction)
            {
                Report("TS1262", "Identifier expected. 'await' is a reserved word at the top-level of a module.", id);
            }
        }
    }

    private void CheckPattern(Expression pattern, Context c)
    {
        DeepSource.Check();
        switch (pattern)
        {
            case Identifier id:
                CheckBinding(id, c);
                break;
            case ObjectBindingPattern o:
                foreach (var el in o.Elements)
                {
                    CheckElement(el, c);
                }

                break;
            case ArrayBindingPattern a:
                foreach (var el in a.Elements)
                {
                    if (el is not null)
                    {
                        CheckElement(el, c);
                    }
                }

                break;
        }
    }

    private void CheckElement(BindingElement el, Context c)
    {
        if (el.IsRest && el.Initializer is not null)
        {
            Report("TS1186", "A rest element cannot have an initializer.", el);
        }

        CheckPattern(el.Name, c);
    }

    // ---------- statements ----------

    private void Visit(Node node, Context c)
    {
        DeepSource.Check();
        if (c.Ambient && node is Statement and not (Declaration or ImportDeclaration or ExportNamedDeclaration or ExportAllDeclaration
            or ExportDefaultExpression or ExportAssignment or NamespaceExportDeclaration or EmptyStatement or Block))
        {
            Report("TS1036", "Statements are not allowed in ambient contexts.", node);
            return;
        }

        if (node is NamespaceDeclaration && !c.TopLevel)
        {
            Report("TS1235", "A namespace declaration is only allowed at the top level of a namespace or module.", node);
        }

        c = c with { TopLevel = node is NamespaceDeclaration };
        if (node is Declaration declaration)
        {
            c = c with { Ambient = c.Ambient || declaration.IsAmbient };
            if (declaration is not ClassDeclaration && declaration.Decorators.Count > 0)
            {
                CheckDecorators(declaration.Decorators);
            }
        }

        switch (node)
        {
            case VariableStatement v:
                CheckVariables(v.List, c, requireInitializer: !c.Ambient);
                return;
            case VariableDeclarationList list:
                CheckVariables(list, c, requireInitializer: !c.Ambient);
                return;
            case ForInStatement f:
                VisitForEach(f.Left, f.Right, f.Body, "in", c);
                return;
            case ForOfStatement f:
                VisitForEach(f.Left, f.Right, f.Body, "of", c);
                return;
            case ForStatement f:
                Children(f, c with { InLoop = true });
                return;
            case WhileStatement w:
                Children(w, c with { InLoop = true });
                return;
            case DoWhileStatement d:
                Children(d, c with { InLoop = true });
                return;
            case SwitchStatement s:
                Children(s, c with { InSwitch = true });
                return;
            case LabeledStatement l:
                VisitLabeled(l, c);
                return;
            case BreakStatement b:
                CheckJump(b, b.Label, isContinue: false, c);
                return;
            case ContinueStatement s:
                CheckJump(s, s.Label, isContinue: true, c);
                return;
            case CatchClause k:
                if (k.ParamType is not null and not KeywordType { Keyword: "any" or "unknown" })
                {
                    Report("TS1196", "Catch clause variable type annotation must be 'any' or 'unknown' if specified.", k.ParamType);
                }

                if (k.Param is not null)
                {
                    CheckPattern(k.Param, c);
                }

                Children(k, c);
                return;
            case FunctionDeclaration f:
                CheckBinding(f.Name, c with { Async = false });
                CheckAmbientFunction(f, f.Body, f.IsAsync, f.IsGenerator, c);
                VisitFunction(f, f.Parameters, f.Body, f.IsAsync, c);
                return;
            case FunctionExpression f:
                CheckBinding(f.Name, c with { Async = f.IsAsync, InFunction = true });
                VisitFunction(f, f.Parameters, f.Body, f.IsAsync, c);
                return;
            case ArrowFunction f:
                VisitFunction(f, f.Parameters, f.Body, f.IsAsync, c);
                return;
            case ClassDeclaration k:
                CheckBinding(k.Name, c);
                CheckClass(k.Members, c);
                Children(k, c);
                return;
            case ClassExpression k:
                CheckBinding(k.Name, c);
                CheckClass(k.Members, c);
                Children(k, c);
                return;
            case EnumDeclaration e:
                CheckBinding(e.Name, c);
                break;
            case MethodDeclaration m:
                VisitFunction(m, m.Parameters, m.Body, m.Modifiers.HasFlag(Modifiers.Async), c);
                return;
            case AccessorDeclaration a:
                CheckAccessor(a, a.IsGetter, a.Parameters);
                VisitFunction(a, a.Parameters, a.Body, false, c);
                return;
            case ConstructorDeclaration k:
                VisitFunction(k, k.Parameters, k.Body, false, c);
                return;
            case StaticBlock s:
                Children(s, Boundary(c) with { Async = true });
                return;
            case MethodSignature { Kind: MethodKind.Get or MethodKind.Set } m:
                CheckAccessor(m, m.Kind == MethodKind.Get, m.Parameters);
                break;
            case IndexSignature i:
                if ((i.Modifiers & ~(Modifiers.Readonly | Modifiers.Static)) != 0)
                {
                    Report("TS1071", "Modifiers cannot appear on an index signature.", i);
                }

                if (i.Type is null)
                {
                    Report("TS1021", "An index signature must have a type annotation.", i);
                }

                break;
            case AssignmentExpression { Left: ObjectLiteral or ArrayLiteral } pattern:
                // a destructuring target may name a property twice; its parts still get every other check
                SyntaxWalk.ForEachChild(pattern.Left, child => Children(child, c));
                Visit(pattern.Right, c);
                return;
            case ObjectLiteral o:
                CheckObject(o);
                break;
            case UnaryExpression { Operator: "delete", Operand: Identifier } u when !c.Ambient:
                Report("TS1102", "'delete' cannot be called on an identifier in strict mode.", u);
                break;
            case LiteralExpression { Kind: LiteralKind.Number or LiteralKind.String } literal:
                CheckLiteral(literal);
                return;
        }

        Children(node, c);
    }

    private void Children(Node node, Context c) => SyntaxWalk.ForEachChild(node, child => Visit(child, c));

    private static Context Boundary(Context c) =>
        c with { InFunction = true, InLoop = false, InSwitch = false, FunctionLabels = c.Labels, OuterTargets = c.OuterTargets || c.InLoop || c.InSwitch };

    private void VisitForEach(Node left, Expression right, Statement body, string kind, Context c)
    {
        if (left is VariableDeclarationList list)
        {
            if (list.Declarations.Count > 1)
            {
                Report("TS1188", $"Only a single variable declaration is allowed in a 'for...{kind}' statement.", list);
            }

            CheckVariables(list, c, requireInitializer: false);
        }
        else
        {
            Visit(left, c);
        }

        Visit(right, c);
        Visit(body, c with { InLoop = true });
    }

    private void CheckVariables(VariableDeclarationList list, Context c, bool requireInitializer)
    {
        foreach (var d in list.Declarations)
        {
            CheckPattern(d.Name, c);
            if (requireInitializer && d.Initializer is null)
            {
                if (d.Name is not Identifier)
                {
                    Report("TS1182", "A destructuring declaration must have an initializer.", d.Name);
                }
                else if (list.Kind == VariableKind.Const)
                {
                    Report("TS1155", "'const' declarations must be initialized.", d.Name);
                }
            }

            if (c.Ambient && d.Initializer is not null && !(list.Kind == VariableKind.Const && d.Type is null && IsAmbientConstant(d.Initializer)))
            {
                Report("TS1039", "Initializers are not allowed in ambient contexts.", d.Initializer);
            }

            Children(d, c);
        }
    }

    private static bool IsAmbientConstant(Expression e) =>
        e is LiteralExpression or MemberExpression or ElementAccessExpression or TemplateExpression { Expressions.Count: 0 }
        || e is UnaryExpression { Operator: "-", Operand: LiteralExpression };

    private void VisitLabeled(LabeledStatement l, Context c)
    {
        string name = l.Label.Name;
        for (int i = c.FunctionLabels; i < _labels.Count; i++)
        {
            if (_labels[i].Name == name)
            {
                Report("TS1114", $"Duplicate label '{name}'.", l.Label);
                break;
            }
        }

        var body = l.Body;
        for (int i = 0; i < 100 && body is LabeledStatement inner; i++)
        {
            body = inner.Body;
        }

        _labels.Add(new Label(name, body is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement));
        Visit(l.Body, c with { Labels = _labels.Count });
        _labels.RemoveAt(_labels.Count - 1);
    }

    private void CheckJump(Statement jump, Identifier? label, bool isContinue, Context c)
    {
        if (label is null)
        {
            if (!(c.InLoop || (!isContinue && c.InSwitch)))
            {
                if (c.OuterTargets)
                {
                    Report("TS1107", "Jump target cannot cross function boundary.", jump);
                }
                else if (isContinue)
                {
                    Report("TS1104", "A 'continue' statement can only be used within an enclosing iteration statement.", jump);
                }
                else
                {
                    Report("TS1105", "A 'break' statement can only be used within an enclosing iteration or switch statement.", jump);
                }
            }

            return;
        }

        for (int i = _labels.Count - 1; i >= 0; i--)
        {
            if (_labels[i].Name != label.Name)
            {
                continue;
            }

            if (i < c.FunctionLabels)
            {
                Report("TS1107", "Jump target cannot cross function boundary.", jump);
            }
            else if (isContinue && !_labels[i].IsLoop)
            {
                Report("TS1115", "A 'continue' statement can only jump to a label of an enclosing iteration statement.", jump);
            }

            return;
        }

        if (isContinue)
        {
            Report("TS1115", "A 'continue' statement can only jump to a label of an enclosing iteration statement.", jump);
        }
        else
        {
            Report("TS1116", "A 'break' statement can only jump to a label of an enclosing statement.", jump);
        }
    }

    // ---------- functions ----------

    private void CheckAmbientFunction(Node at, Block? body, bool isAsync, bool isGenerator, Context c)
    {
        if (!c.Ambient)
        {
            return;
        }

        if (body is not null)
        {
            Report("TS1183", "An implementation cannot be declared in ambient contexts.", body);
        }

        if (isAsync)
        {
            Report("TS1040", "'async' modifier cannot be used in an ambient context.", at);
        }

        if (isGenerator)
        {
            Report("TS1221", "Generators are not allowed in an ambient context.", at);
        }
    }

    private void VisitFunction(Node function, IReadOnlyList<Parameter> parameters, Node? body, bool isAsync, Context c)
    {
        var inner = Boundary(c) with { Async = isAsync };
        CheckParameters(parameters, inner with { Ambient = c.Ambient || body is null });
        SyntaxWalk.ForEachChild(function, child =>
        {
            if (child is Parameter p)
            {
                // the name was checked above; decorators and defaults are expressions like any other
                foreach (var d in p.Decorators)
                {
                    Visit(d, inner);
                }

                if (p.Initializer is not null)
                {
                    Visit(p.Initializer, inner);
                }
            }
            else
            {
                Visit(child, inner);
            }
        });
    }

    private void CheckParameters(IReadOnlyList<Parameter> parameters, Context c)
    {
        bool optional = false;
        for (int i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (p.Name is Identifier { Name: "this" })
            {
                if (p.Modifiers != 0 || p.Decorators.Count > 0)
                {
                    Report("TS1433", "Neither decorators nor modifiers may be applied to 'this' parameters.", p);
                }

                continue;
            }

            CheckPattern(p.Name, c);
            if (p.IsRest)
            {
                if (i != parameters.Count - 1)
                {
                    Report("TS1014", "A rest parameter must be last in a parameter list.", p);
                }

                if (p.Initializer is not null)
                {
                    Report("TS1048", "A rest parameter cannot have an initializer.", p);
                }

                if (p.IsOptional)
                {
                    Report("TS1047", "A rest parameter cannot be optional.", p);
                }
            }
            else if (p.IsOptional)
            {
                optional = true;
                if (p.Initializer is not null)
                {
                    Report("TS1015", "Parameter cannot have question mark and initializer.", p);
                }
            }
            else if (optional && p.Initializer is null)
            {
                Report("TS1016", "A required parameter cannot follow an optional parameter.", p);
            }
        }
    }

    private void CheckAccessor(Node accessor, bool isGetter, IReadOnlyList<Parameter> parameters)
    {
        int count = parameters.Count(p => p.Name is not Identifier { Name: "this" });
        if (isGetter)
        {
            if (count != 0)
            {
                Report("TS1054", "A 'get' accessor cannot have parameters.", accessor);
            }

            return;
        }

        if (count != 1)
        {
            Report("TS1049", "A 'set' accessor must have exactly one parameter.", accessor);
            return;
        }

        var value = parameters[^1];
        if (value.IsRest)
        {
            Report("TS1053", "A 'set' accessor cannot have rest parameter.", value);
        }

        if (value.IsOptional)
        {
            Report("TS1051", "A 'set' accessor cannot have an optional parameter.", value);
        }

        if (value.Initializer is not null)
        {
            Report("TS1052", "A 'set' accessor parameter cannot have an initializer.", value);
        }
    }

    // ---------- classes, objects, literals ----------

    private void CheckDecorators(IReadOnlyList<Decorator> decorators)
    {
        foreach (var d in decorators)
        {
            // a host's documentation markers are not applied at run time, so they may sit on any declaration
            var expression = d.Expression;
            string? name = expression switch { Identifier id => id.Name, CallExpression { Callee: Identifier id } => id.Name, _ => null };
            if (name is null || !(_links.Contains(name) || _transients.Contains(name)))
            {
                Report("TS1206", "Decorators are not valid here.", d);
            }
        }
    }

    private void CheckClass(IReadOnlyList<Node> members, Context c)
    {
        foreach (var node in members)
        {
            if (node is not MemberNode m)
            {
                continue;
            }

            var mods = m.Modifiers;
            bool isStatic = mods.HasFlag(Modifiers.Static), isPrivate = mods.HasFlag(Modifiers.Private);
            bool abstractMember = mods.HasFlag(Modifiers.Abstract);
            bool ambient = c.Ambient || mods.HasFlag(Modifiers.Declare);
            if (abstractMember)
            {
                if (isStatic)
                {
                    Report("TS1243", "'static' modifier cannot be used with 'abstract' modifier.", m);
                }
                else if (isPrivate)
                {
                    Report("TS1243", "'private' modifier cannot be used with 'abstract' modifier.", m);
                }
                else if (mods.HasFlag(Modifiers.Async))
                {
                    Report("TS1243", "'async' modifier cannot be used with 'abstract' modifier.", m);
                }
            }

            if (mods.HasFlag(Modifiers.Declare) && m is not PropertyDeclaration and not IndexSignature)
            {
                Report("TS1031", "'declare' modifier cannot appear on class elements of this kind.", m);
            }

            switch (m)
            {
                case ConstructorDeclaration k:
                    if (mods.HasFlag(Modifiers.Async))
                    {
                        Report("TS1089", "'async' modifier cannot appear on a constructor declaration.", k);
                    }

                    if (isStatic || abstractMember)
                    {
                        Report("TS1089", $"'{(isStatic ? "static" : "abstract")}' modifier cannot appear on a constructor declaration.", k);
                    }

                    CheckAmbientFunction(k, k.Body, false, false, c with { Ambient = ambient });
                    CheckDecorators(k.Decorators);
                    break;
                case MethodDeclaration method:
                    if (method.Name is Identifier { Name: "constructor" })
                    {
                        if (method.TypeParameters.Count > 0)
                        {
                            Report("TS1092", "Type parameters cannot appear on a constructor declaration.", method);
                        }

                        if (method.IsGenerator)
                        {
                            Report("TS1368", "Class constructor may not be a generator.", method);
                        }
                    }

                    if (abstractMember && method.Body is not null)
                    {
                        Report("TS1245", $"Method '{MemberName(method.Name)}' cannot have an implementation because it is marked abstract.", method);
                    }

                    if (method.Body is null && method.IsGenerator && !ambient)
                    {
                        Report("TS1222", "An overload signature cannot be declared as a generator.", method);
                    }

                    CheckAmbientFunction(method, method.Body, mods.HasFlag(Modifiers.Async), method.IsGenerator, c with { Ambient = ambient });
                    break;
                case AccessorDeclaration accessor:
                    if (mods.HasFlag(Modifiers.Async))
                    {
                        Report("TS1042", "'async' modifier cannot be used here.", accessor);
                    }

                    if (abstractMember && accessor.Body is not null)
                    {
                        Report("TS1318", "An abstract accessor cannot have an implementation.", accessor);
                    }

                    CheckAmbientFunction(accessor, accessor.Body, false, false, c with { Ambient = ambient });
                    break;
                case PropertyDeclaration property:
                    if (mods.HasFlag(Modifiers.Async))
                    {
                        Report("TS1042", "'async' modifier cannot be used here.", property);
                    }

                    if (property.Initializer is not null && abstractMember)
                    {
                        Report("TS1267", $"Property '{MemberName(property.Name)}' cannot have an initializer because it is marked abstract.", property);
                    }
                    else if (property.Initializer is not null && ambient && !(mods.HasFlag(Modifiers.Readonly) && property.Type is null && IsAmbientConstant(property.Initializer)))
                    {
                        Report("TS1039", "Initializers are not allowed in ambient contexts.", property.Initializer);
                    }

                    break;
                case StaticBlock or IndexSignature:
                    CheckDecorators(m.Decorators);
                    break;
            }
        }
    }

    private static string MemberName(Node name) => name switch { Identifier i => i.Name, LiteralExpression l => l.Value, PrivateIdentifier p => "#" + p.Name, _ => "[computed]" };

    private void CheckObject(ObjectLiteral literal)
    {
        // 1: a value, 2: a getter, 4: a setter
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var property in literal.Properties)
        {
            (Node? name, int kind) = property switch
            {
                PropertyAssignment p => (p.Name, 1),
                ShorthandProperty p => (p.Name, 1),
                MethodDeclaration p => (p.Name, 1),
                AccessorDeclaration p => (p.Name, p.IsGetter ? 2 : 4),
                _ => ((Node?)null, 0),
            };
            if (property is MethodDeclaration or AccessorDeclaration && property is MemberNode { Decorators.Count: > 0 } decorated)
            {
                CheckDecorators(decorated.Decorators);
            }

            string? key = name switch { Identifier i => i.Name, LiteralExpression l => l.Value, _ => null };
            if (key is null || key == "__proto__")
            {
                continue;
            }

            int before = seen.GetValueOrDefault(key);
            if (before != 0 && !(before + kind == 6 && before != kind))
            {
                Report("TS1117", "An object literal cannot have multiple properties with the same name.", name!);
            }

            seen[key] = before | kind;
        }
    }

    private void CheckLiteral(LiteralExpression literal)
    {
        string raw = literal.Raw;
        if (literal.Kind == LiteralKind.String)
        {
            for (int i = raw.IndexOf('\\', StringComparison.Ordinal); i >= 0 && i + 1 < raw.Length; i = raw.IndexOf('\\', i + 2))
            {
                char next = raw[i + 1];
                if (next is >= '1' and <= '7' || (next == '0' && i + 2 < raw.Length && char.IsAsciiDigit(raw[i + 2])))
                {
                    Report("TS1487", "Octal escape sequences are not allowed.", literal);
                    return;
                }
            }

            return;
        }

        if (raw.Length < 2 || raw[0] != '0')
        {
            return;
        }

        if (char.IsAsciiDigit(raw[1]))
        {
            if (raw.AsSpan().ContainsAny('8', '9'))
            {
                Report("TS1489", "Decimals with leading zeros are not allowed.", literal);
            }
            else
            {
                Report("TS1121", $"Octal literals are not allowed. Use the syntax '0o{raw.TrimStart('0')}'.", literal);
            }

            return;
        }

        if (raw.Length == 2 || (raw.Length == 3 && raw[2] == 'n'))
        {
            switch (raw[1])
            {
                case 'x' or 'X':
                    Report("TS1125", "Hexadecimal digit expected.", literal);
                    break;
                case 'b' or 'B':
                    Report("TS1177", "Binary digit expected.", literal);
                    break;
                case 'o' or 'O':
                    Report("TS1178", "Octal digit expected.", literal);
                    break;
            }
        }
    }
}
