using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.Unicode;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>A tree a host built, with the original text its spans point into; what an entry call logs and a replay runs again.</summary>
internal sealed class BuiltUnit(Program tree, SourceText source)
{
    internal Program Tree { get; } = tree;

    internal SourceText Source { get; } = source;
}

/// <summary>
/// Turns a tree a host built into the tree the engine runs. The engine does not trust a built tree: it checks that every node is one a parser could
/// have produced where it stands, writes the tree as text (<see cref="TreePrinter"/>) and parses that text, so scope analysis and every early error are the
/// parser's own, and then puts the original spans, parenthesization and host data onto the parsed nodes. A tree that does not read back as the same tree is
/// refused with a report at the node that differs. The built tree is never changed, so one tree can be compiled again and again.
/// </summary>
internal static class TreeBinder
{
    /// <summary>The longest text a built tree may be written as, in UTF-16 code units; past it the tree is refused (a limit, like source length).</summary>
    private const int MaxChars = 1 << 27;

    private const int MaxDiagnostics = 100;

    internal static ParseResult Bind(Program tree, SourceText source, ParseGoal goal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(source);
        var diags = new List<Diagnostic>();
        if (!Preflight(tree, source, goal, diags, ct))
        {
            return new ParseResult(tree, source, diags);
        }

        var printer = new TreePrinter(MaxChars);
        printer.Print(tree);
        if (printer.TooLarge)
        {
            diags.Add(Make(source, tree, "tree-too-large", "Invalid syntax tree: the tree is too large to check (more than " + MaxChars + " characters when written as source)"));
            return new ParseResult(tree, source, diags);
        }

        ct.ThrowIfCancellationRequested();
        var generated = new SourceText(printer.Text.ToString(), source.Name);
        ParseResult parsed = JsParser.Parse(generated, new ParseOptions { Goal = goal, FileName = source.Name }, ct);
        if (parsed.HasErrors)
        {
            foreach (Diagnostic d in parsed.Diagnostics)
            {
                if (d.Severity == Severity.Error)
                {
                    diags.Add(MapDiagnostic(d, printer, source));
                    if (diags.Count >= MaxDiagnostics)
                    {
                        break;
                    }
                }
            }

            return new ParseResult(tree, source, diags);
        }

        if (!Transfer(tree, parsed, printer, source, diags, ct))
        {
            return new ParseResult(tree, source, diags);
        }

        return new ParseResult(parsed.Program, source, Array.Empty<Diagnostic>(), parsed.AsyncBody);
    }

    // ---- diagnostics ----------------------------------------------------------------------------

    private static Diagnostic Make(SourceText source, Node node, string code, string headline)
    {
        int len = source.Text.Length;
        int start = Math.Clamp(node.Start, 0, len);
        int end = Math.Clamp(node.End, start, len);
        return new Diagnostic("SyntaxError", code, headline, source, new Span(start, end)) { PrimaryLabel = "this " + node.Kind + " node" };
    }

    private static Span Map(Span g, TreePrinter printer, SourceText source)
    {
        int i = Locate(printer, g.Start, g.End);
        if (i < 0)
        {
            return new Span(0, 0);
        }

        Node n = printer.Nodes[i];
        int len = source.Text.Length;
        int start = Math.Clamp(n.Start, 0, len);
        return new Span(start, Math.Clamp(n.End, start, len));
    }

    /// <summary>The innermost written node whose text contains the generated range, or -1.</summary>
    private static int Locate(TreePrinter printer, int start, int end)
    {
        List<int> starts = printer.Starts;
        int lo = 0;
        int hi = starts.Count - 1;
        int found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (starts[mid] <= start)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        while (found >= 0 && printer.Ends[found] < end)
        {
            found = printer.Parents[found];
        }

        return found;
    }

    private static Diagnostic MapDiagnostic(Diagnostic d, TreePrinter printer, SourceText source)
    {
        var mapped = new Diagnostic(d.Kind, d.Code, d.Headline, source, Map(d.PrimarySpan, printer, source), d.Severity) { PrimaryLabel = d.PrimaryLabel };
        foreach (Label l in d.SecondaryLabels)
        {
            mapped.SecondaryLabels.Add(l with { Span = Map(l.Span, printer, source) });
        }

        mapped.Notes.AddRange(d.Notes);
        mapped.Help.AddRange(d.Help);
        return mapped;
    }

    // ---- what a parser could not have produced ------------------------------------------------

    private static bool IsIdentifierName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < name.Length; i++)
        {
            bool first = i == 0;
            int cp = name[i];
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                cp = char.ConvertToUtf32(name[i], name[i + 1]);
                i++;
            }

            if (first ? !CharClass.IsIdStart(cp) : !CharClass.IsIdContinue(cp))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPatternLike(Node n) => n is Identifier or ArrayPattern or ObjectPattern or AssignmentPattern or RestElement or MemberExpression;

    private static bool IsBindingTarget(Node n) => n is Identifier or ArrayPattern or ObjectPattern;

    private static bool IsKey(Node n, bool computed, bool allowPrivate) => computed
        ? n is Expression
        : n is Identifier or StringLiteral or NumberLiteral or BigIntLiteral || (allowPrivate && n is PrivateIdentifier);

    private static bool IsModuleName(Node n) => n is Identifier or StringLiteral;

    private static bool Preflight(Program root, SourceText source, ParseGoal goal, List<Diagnostic> diags, CancellationToken ct)
    {
        if (goal == ParseGoal.Eval)
        {
            throw new ArgumentException("A built tree can be a script, a module or an async function body.", nameof(goal));
        }

        if (root.IsModule != (goal == ParseGoal.Module))
        {
            diags.Add(Make(source, root, "tree-goal", root.IsModule ? "Invalid syntax tree: a module tree cannot run as a script or an async function body" : "Invalid syntax tree: a script tree cannot run as a module"));
            return false;
        }

        int textLength = source.Text.Length;
        var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Node>();
        var kids = new List<Node?>();
        stack.Push(root);
        int count = 0;
        while (stack.Count > 0 && diags.Count < MaxDiagnostics)
        {
            Node n = stack.Pop();
            if ((++count & 0x3FF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (!seen.Add(n))
            {
                diags.Add(Make(source, n, "tree-duplicate-node", "Invalid syntax tree: this node appears more than once (a node may be used in one place; build a separate node for each use)"));
                continue;
            }

            if (n is ErrorExpression or ErrorStatement)
            {
                diags.Add(Make(source, n, "tree-error-node", "Invalid syntax tree: error placeholders are made only by the parser's error recovery and cannot be run"));
                continue;
            }

            if (n.Start < 0 || n.End < n.Start || n.End > textLength)
            {
                diags.Add(Make(source, n, "tree-span", "Invalid syntax tree: the span " + n.Start + ".." + n.End + " of this " + n.Kind + " is outside the original text (length " + textLength + ")"));
            }

            CheckNode(n, source, diags);
            kids.Clear();
            NodeShape.Children(n, kids);
            for (int i = kids.Count - 1; i >= 0; i--)
            {
                if (kids[i] is { } c)
                {
                    stack.Push(c);
                }
            }
        }

        return diags.Count == 0;
    }

    private static void Bad(List<Diagnostic> diags, SourceText source, Node node, string what)
        => diags.Add(Make(source, node, "tree-category", "Invalid syntax tree: " + what));

    private static void CheckNode(Node n, SourceText source, List<Diagnostic> diags)
    {
        switch (n)
        {
            case Identifier id when !IsIdentifierName(id.Name):
                Bad(diags, source, n, "\"" + id.Name + "\" is not a valid identifier name");
                break;
            case PrivateIdentifier pi when !IsIdentifierName(pi.Name):
                Bad(diags, source, n, "\"#" + pi.Name + "\" is not a valid private name");
                break;
            case NumberLiteral num when double.IsNaN(num.Value) || double.IsNegativeInfinity(num.Value) || num.Value < 0 || (num.Value == 0 && double.IsNegative(num.Value)):
                Bad(diags, source, n, "a number literal is not negative or NaN (write a negative number as a unary minus)");
                break;
            case BigIntLiteral big when big.Value.Sign < 0:
                Bad(diags, source, n, "a BigInt literal is not negative (write a negative BigInt as a unary minus)");
                break;
            case RegExpLiteral re:
                if (re.Pattern.Length == 0)
                {
                    Bad(diags, source, n, "a regular expression literal has a pattern (write (?:) for an empty one)");
                }

                foreach (char f in re.Flags)
                {
                    if (!(f is >= 'a' and <= 'z' or >= 'A' and <= 'Z'))
                    {
                        Bad(diags, source, n, "the flags of a regular expression literal are letters");
                        break;
                    }
                }

                break;
            case TemplateLiteral tl:
                if (tl.Quasis.Count != tl.Expressions.Count + 1)
                {
                    Bad(diags, source, n, "a template literal has one more literal chunk than it has substitutions");
                }
                else
                {
                    for (int i = 0; i < tl.Quasis.Count; i++)
                    {
                        if (tl.Quasis[i].Tail != (i == tl.Quasis.Count - 1))
                        {
                            Bad(diags, source, tl.Quasis[i], "only the last chunk of a template literal is the tail");
                        }
                    }
                }

                break;
            case ExpressionStatement { Directive: { } raw } es:
                if ((TreePrinter.HasBare(raw, '\'') && TreePrinter.HasBare(raw, '"')) || HasBareLineBreak(raw) || (raw.Length > 0 && EndsInOpenEscape(raw)))
                {
                    Bad(diags, source, es, "the text of a directive is the text between its quotes, without a bare quote of both kinds, a line break or a trailing backslash");
                }

                break;
            case ArrayLiteral al:
                foreach (Node? e in al.Elements)
                {
                    if (e is not null && e is not (Expression or SpreadElement))
                    {
                        Bad(diags, source, e, "an array literal holds expressions and spreads, not a " + e.Kind);
                    }
                }

                break;
            case ObjectLiteral ol:
                foreach (Node p in ol.Properties)
                {
                    if (p is not (Property or SpreadElement))
                    {
                        Bad(diags, source, p, "an object literal holds properties and spreads, not a " + p.Kind);
                    }
                }

                break;
            case Property p:
                if (!IsKey(p.Key, p.Computed, false))
                {
                    Bad(diags, source, p.Key, "a " + p.Key.Kind + " cannot be the key of a property");
                }

                if (p.PropertyKind != PropertyKind.Init && p.Value is not FunctionNode { IsArrow: false })
                {
                    Bad(diags, source, p.Value, "the value of a method or accessor is a function");
                }
                else if (p.Value is Statement or PrivateIdentifier or SpreadElement)
                {
                    Bad(diags, source, p.Value, "a " + p.Value.Kind + " cannot be the value of a property");
                }

                break;
            case FunctionNode f:
                foreach (Node prm in f.Params)
                {
                    if (!(prm is Identifier or ArrayPattern or ObjectPattern or AssignmentPattern or RestElement))
                    {
                        Bad(diags, source, prm, "a " + prm.Kind + " cannot be a parameter");
                    }
                }

                if (f.Body is not (BlockStatement or Expression) || (!f.IsArrow && f.Body is not BlockStatement))
                {
                    Bad(diags, source, f.Body, "the body of a function is a block (an arrow function may have an expression)");
                }

                if (f.IsArrow && (f.IsGenerator || f.Id is not null))
                {
                    Bad(diags, source, f, "an arrow function is neither a generator nor named");
                }

                break;
            case ClassNode c:
                foreach (Node m in c.Members)
                {
                    if (m is not (MethodDefinition or PropertyDefinition or StaticBlock))
                    {
                        Bad(diags, source, m, "a class body holds methods, fields and static blocks, not a " + m.Kind);
                    }
                }

                break;
            case MethodDefinition md:
                if (!IsKey(md.Key, md.Computed, true))
                {
                    Bad(diags, source, md.Key, "a " + md.Key.Kind + " cannot be the key of a method");
                }

                if (md.Value.IsArrow)
                {
                    Bad(diags, source, md.Value, "the function of a method is not an arrow function");
                }

                break;
            case PropertyDefinition pd when !IsKey(pd.Key, pd.Computed, true):
                Bad(diags, source, pd.Key, "a " + pd.Key.Kind + " cannot be the key of a field");
                break;
            case StaticBlock sb:
                foreach (Node s in sb.Body)
                {
                    if (s is not Statement)
                    {
                        Bad(diags, source, s, "a static block holds statements, not a " + s.Kind);
                    }
                }

                break;
            case BinaryExpression be when be.Left is not Expression && !(be.Left is PrivateIdentifier && be.Operator == BinaryOp.In):
                Bad(diags, source, be.Left, "a " + be.Left.Kind + " cannot be an operand (a private name is only the left side of in)");
                break;
            case AssignmentExpression ae when ae.Left is not (Expression or ArrayPattern or ObjectPattern):
                Bad(diags, source, ae.Left, "a " + ae.Left.Kind + " cannot be assigned to");
                break;
            case CallExpression call:
                CheckArguments(call.Arguments, source, diags);
                break;
            case NewExpression ne:
                CheckArguments(ne.Arguments, source, diags);
                break;
            case MemberExpression me when me.Computed ? me.Property is not Expression : me.Property is not (Identifier or PrivateIdentifier):
                Bad(diags, source, me.Property, "a " + me.Property.Kind + " cannot be the property of a member access");
                break;
            case ArrayPattern ap:
                foreach (Node? e in ap.Elements)
                {
                    if (e is not null && !IsPatternLike(e))
                    {
                        Bad(diags, source, e, "a " + e.Kind + " cannot be an element of an array pattern");
                    }
                }

                break;
            case ObjectPattern op:
                foreach (Node p in op.Properties)
                {
                    if (p is not (Property or RestElement))
                    {
                        Bad(diags, source, p, "an object pattern holds properties and a rest element, not a " + p.Kind);
                    }
                }

                break;
            case AssignmentPattern apt when !IsPatternLike(apt.Left):
                Bad(diags, source, apt.Left, "a " + apt.Left.Kind + " cannot be the target of a default value");
                break;
            case RestElement rest when !IsPatternLike(rest.Argument):
                Bad(diags, source, rest.Argument, "a " + rest.Argument.Kind + " cannot be the target of a rest element");
                break;
            case VariableDeclarator vd when !IsBindingTarget(vd.Id):
                Bad(diags, source, vd.Id, "a " + vd.Id.Kind + " cannot be declared");
                break;
            case BlockStatement b:
                CheckStatements(b.Body, source, diags);
                break;
            case Program p:
                CheckStatements(p.Body, source, diags);
                break;
            case SwitchCase sc:
                CheckStatements(sc.Consequent, source, diags);
                break;
            case IfStatement ifs:
                CheckStatement(ifs.Consequent, source, diags);
                if (ifs.Alternate is not null)
                {
                    CheckStatement(ifs.Alternate, source, diags);
                }

                break;
            case ForStatement fs:
                if (fs.Init is not null && fs.Init is not (VariableDeclaration or Expression))
                {
                    Bad(diags, source, fs.Init, "a " + fs.Init.Kind + " cannot start a for statement");
                }

                CheckStatement(fs.Body, source, diags);
                break;
            case ForInStatement fi:
                CheckForLeft(fi.Left, source, diags);
                CheckStatement(fi.Body, source, diags);
                break;
            case ForOfStatement fo:
                CheckForLeft(fo.Left, source, diags);
                CheckStatement(fo.Body, source, diags);
                break;
            case WhileStatement w:
                CheckStatement(w.Body, source, diags);
                break;
            case DoWhileStatement dw:
                CheckStatement(dw.Body, source, diags);
                break;
            case LabeledStatement l:
                CheckStatement(l.Body, source, diags);
                break;
            case WithStatement ws:
                CheckStatement(ws.Body, source, diags);
                break;
            case CatchClause cc when cc.Param is not null && !IsBindingTarget(cc.Param):
                Bad(diags, source, cc.Param, "a " + cc.Param.Kind + " cannot be a catch parameter");
                break;
            case ExportNamedDeclaration { Declaration: { } d } when d is not (VariableDeclaration or FunctionDeclaration or ClassDeclaration):
                Bad(diags, source, d, "a " + d.Kind + " cannot be exported as a declaration");
                break;
            case ExportDefaultDeclaration ed when ed.Declaration is Statement && ed.Declaration is not (FunctionDeclaration or ClassDeclaration):
                Bad(diags, source, ed.Declaration, "a " + ed.Declaration.Kind + " cannot be exported as the default");
                break;
            case ExportDefaultDeclaration ed2 when ed2.Declaration is not (Statement or Expression):
                Bad(diags, source, ed2.Declaration, "a " + ed2.Declaration.Kind + " cannot be exported as the default");
                break;
            case ImportSpecifier { Imported: { } imp } when !IsModuleName(imp):
                Bad(diags, source, imp, "an imported name is an identifier or a string");
                break;
            case ExportSpecifier es2 when !IsModuleName(es2.Local) || !IsModuleName(es2.Exported):
                Bad(diags, source, es2, "an exported name is an identifier or a string");
                break;
            case ExportAllDeclaration { Exported: { } ex } when !IsModuleName(ex):
                Bad(diags, source, ex, "an exported name is an identifier or a string");
                break;
            case ImportAttribute ia when !IsModuleName(ia.Key):
                Bad(diags, source, ia.Key, "an import attribute key is an identifier or a string");
                break;
        }
    }

    /// <summary>True for a line terminator that is not the character a backslash escapes (a line continuation is allowed in a string).</summary>
    private static bool HasBareLineBreak(string raw)
    {
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\')
            {
                if (i + 2 < raw.Length && raw[i + 1] == '\r' && raw[i + 2] == '\n')
                {
                    i++;
                }

                i++;
            }
            else if (raw[i] is '\n' or '\r' or '\u2028' or '\u2029')
            {
                return true;
            }
        }

        return false;
    }

    private static bool EndsInOpenEscape(string raw)
    {
        int slashes = 0;
        for (int i = raw.Length - 1; i >= 0 && raw[i] == '\\'; i--)
        {
            slashes++;
        }

        return (slashes & 1) == 1;
    }

    private static void CheckArguments(IReadOnlyList<Node> args, SourceText source, List<Diagnostic> diags)
    {
        foreach (Node a in args)
        {
            if (a is not (Expression or SpreadElement))
            {
                Bad(diags, source, a, "a " + a.Kind + " cannot be an argument");
            }
        }
    }

    private static void CheckStatements(IReadOnlyList<Node> list, SourceText source, List<Diagnostic> diags)
    {
        foreach (Node s in list)
        {
            CheckStatement(s, source, diags);
        }
    }

    private static void CheckStatement(Node s, SourceText source, List<Diagnostic> diags)
    {
        if (s is not Statement)
        {
            Bad(diags, source, s, "a " + s.Kind + " cannot be used as a statement");
        }
    }

    private static void CheckForLeft(Node left, SourceText source, List<Diagnostic> diags)
    {
        if (left is not (VariableDeclaration or Expression or ArrayPattern or ObjectPattern))
        {
            Bad(diags, source, left, "a " + left.Kind + " cannot be the left side of for-in or for-of");
        }
    }

    // ---- reading the parsed tree back onto the built one ------------------------------------

    /// <summary>
    /// Walks the built and parsed trees together. They must have the same shape and the same literals and flags; then each parsed node takes the
    /// built node's span, parenthesization and host data, and every scope binding takes the span of the node that declared it.
    /// </summary>
    private static bool Transfer(Program built, ParseResult parsed, TreePrinter printer, SourceText source, List<Diagnostic> diags, CancellationToken ct)
    {
        var pairs = new Stack<(Node B, Node P)>();
        var done = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        var bk = new List<Node?>();
        var pk = new List<Node?>();
        pairs.Push((built, parsed.Program));
        int count = 0;
        while (pairs.Count > 0)
        {
            (Node b, Node p) = pairs.Pop();
            if ((++count & 0x3FF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (b.Kind != p.Kind || !NodeShape.SameScalars(b, p))
            {
                return Mismatch(b, source, diags);
            }

            bk.Clear();
            pk.Clear();
            NodeShape.Children(b, bk);
            NodeShape.Children(p, pk);
            if (bk.Count != pk.Count)
            {
                return Mismatch(b, source, diags);
            }

            for (int i = bk.Count - 1; i >= 0; i--)
            {
                if ((bk[i] is null) != (pk[i] is null))
                {
                    return Mismatch(b, source, diags);
                }

                if (bk[i] is { } bc)
                {
                    pairs.Push((bc, pk[i]!));
                }
            }

            if (!done.Add(p))
            {
                continue;
            }

            p.Start = b.Start;
            p.End = b.End;
            if (p is Expression pe && b is Expression be)
            {
                pe.IsParenthesized = be.IsParenthesized;
            }

            switch (p)
            {
                case FunctionNode pf:
                    pf.HostData = ((FunctionNode)b).HostData;
                    break;
                case ClassNode pc:
                    pc.HostData = ((ClassNode)b).HostData;
                    break;
                case PropertyDefinition pd:
                    pd.HostData = ((PropertyDefinition)b).HostData;
                    break;
            }
        }

        if (parsed.AsyncBody is { } body)
        {
            body.Start = built.Start;
            body.End = built.End;
            body.Body.Start = built.Start;
            body.Body.End = built.End;
        }

        RemapScopes(parsed.Program.Scope, printer, source);
        return true;
    }

    private static bool Mismatch(Node built, SourceText source, List<Diagnostic> diags)
    {
        diags.Add(Make(source, built, "tree-shape", "Invalid syntax tree: this " + built.Kind + " is not what a parser would produce for this tree here (check where it is used, its operator, names and literal values, and that statements that cannot stand alone are inside a block)"));
        return false;
    }

    private static void RemapScopes(Scope top, TreePrinter printer, SourceText source)
    {
        var stack = new Stack<Scope>();
        var seen = new HashSet<Scope>(ReferenceEqualityComparer.Instance);
        stack.Push(top);
        while (stack.Count > 0)
        {
            Scope s = stack.Pop();
            if (!seen.Add(s))
            {
                continue;
            }

            s.Start = Map(new Span(s.Start, s.Start), printer, source).Start;
            foreach (Binding b in s.Bindings.Iter())
            {
                b.Span = Map(b.Span, printer, source);
            }

            foreach (Scope c in s.Children)
            {
                stack.Push(c);
            }
        }
    }
}
