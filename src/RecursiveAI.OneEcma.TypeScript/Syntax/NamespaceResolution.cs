namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>
/// Decides, from the syntax alone, which names inside a namespace mean a property of the namespace object: an exported variable,
/// or an export of another block of the same namespace. Lowering and printing both read the result from the tree, so the two agree.
/// It also marks which namespaces and import aliases leave anything at run time.
/// </summary>
internal sealed class NamespaceResolution
{
    /// <summary>What the blocks of one namespace export, shared by all of them.</summary>
    private sealed class Info
    {
        /// <summary>Exported names that have a value.</summary>
        public HashSet<string> Values { get; } = [];

        public HashSet<string> Types { get; } = [];

        public Dictionary<string, Info> Children { get; } = [];

        public bool Instantiated { get; set; }
    }

    private sealed class Frame(Frame? parent)
    {
        public Frame? Parent { get; } = parent;

        /// <summary>Names bound here by a JavaScript declaration.</summary>
        public HashSet<string> Locals { get; } = [];

        /// <summary>Namespaces visible by name here.</summary>
        public Dictionary<string, Info> Namespaces { get; } = [];

        /// <summary>Names declared here that are types only.</summary>
        public HashSet<string> Types { get; } = [];

        /// <summary>For the frame of a block's exports: the block whose object holds them.</summary>
        public NamespaceDeclaration? Block { get; init; }

        public Info? Exports { get; init; }

        /// <summary>For the frame inside a namespace block.</summary>
        public NamespaceDeclaration? Inside { get; init; }
    }

    private readonly Dictionary<NamespaceDeclaration, Info> _infos = [];

    public static void Run(IReadOnlyList<Statement> statements)
    {
        var pass = new NamespaceResolution();
        var top = new Frame(null);
        pass.Collect(statements, null);
        pass.Declare(statements, top);
        HoistVars(statements, top);
        MarkAliases(statements, top);
        foreach (var s in statements)
        {
            pass.Walk(s, top);
        }
    }

    private static bool IsNamed(NamespaceDeclaration n) => n.Name is not null && n.Body is not null;

    // ---------- what each namespace exports ----------

    private void Collect(IReadOnlyList<Statement> statements, Info? owner)
    {
        DeepSource.Check();
        var local = new Dictionary<string, Info>();
        foreach (var s in statements)
        {
            if (s is not NamespaceDeclaration n || !IsNamed(n))
            {
                continue;
            }

            bool exported = owner is not null && (n.IsExported || n.IsAmbient);
            var siblings = exported ? owner!.Children : local;
            if (!siblings.TryGetValue(n.Name!.Name, out var info))
            {
                siblings[n.Name.Name] = info = new Info();
            }

            _infos[n] = info;
            Collect(n.Body!, info);
            bool instantiated = n.Body!.Any(Instantiates);
            n.IsInstantiated = instantiated;
            info.Instantiated |= instantiated;
            if (exported)
            {
                (instantiated ? owner!.Values : owner!.Types).Add(n.Name.Name);
            }
        }

        if (owner is null)
        {
            return;
        }

        foreach (var s in statements)
        {
            if (s is not Declaration d || d is NamespaceDeclaration || !(d.IsExported || d.IsAmbient))
            {
                continue;
            }

            switch (d)
            {
                case InterfaceDeclaration i:
                    owner.Types.Add(i.Name.Name);
                    break;
                case TypeAliasDeclaration t:
                    owner.Types.Add(t.Name.Name);
                    break;
                default:
                    foreach (var name in DeclaredNames(d))
                    {
                        owner.Values.Add(name);
                    }

                    break;
            }
        }
    }

    private static bool Instantiates(Statement s) => s switch
    {
        InterfaceDeclaration or TypeAliasDeclaration or EmptyStatement => false,
        ImportAliasDeclaration a => a.IsExported && !a.IsTypeOnly,
        NamespaceDeclaration n => n.IsInstantiated,
        _ => true,
    };

    private static IEnumerable<string> DeclaredNames(Declaration d)
    {
        switch (d)
        {
            case VariableStatement v:
                foreach (var decl in v.List.Declarations)
                {
                    foreach (var id in PatternNames(decl.Name))
                    {
                        yield return id.Name;
                    }
                }

                break;
            case FunctionDeclaration { Name: { } f }:
                yield return f.Name;
                break;
            case ClassDeclaration { Name: { } c }:
                yield return c.Name;
                break;
            case EnumDeclaration e:
                yield return e.Name.Name;
                break;
            case ImportAliasDeclaration a:
                yield return a.Name.Name;
                break;
        }
    }

    internal static IEnumerable<Identifier> PatternNames(Expression pattern)
    {
        DeepSource.Check();
        switch (pattern)
        {
            case Identifier id:
                yield return id;
                break;
            case ObjectBindingPattern o:
                foreach (var el in o.Elements)
                {
                    foreach (var n in PatternNames(el.Name))
                    {
                        yield return n;
                    }
                }

                break;
            case ArrayBindingPattern a:
                foreach (var el in a.Elements)
                {
                    if (el is not null)
                    {
                        foreach (var n in PatternNames(el.Name))
                        {
                            yield return n;
                        }
                    }
                }

                break;
        }
    }

    // ---------- what a statement list binds ----------

    /// <summary>Records the lexical declarations of a statement list in <paramref name="frame"/>.</summary>
    private void Declare(IReadOnlyList<Statement> statements, Frame frame)
    {
        foreach (var s in statements)
        {
            switch (s)
            {
                case NamespaceDeclaration n when IsNamed(n):
                    // inside a block, an exported namespace is found through the exports, which merge all blocks
                    if (frame.Inside is null || !(n.IsExported || n.IsAmbient))
                    {
                        if (_infos.TryGetValue(n, out var info))
                        {
                            frame.Namespaces[n.Name!.Name] = info;
                        }
                    }

                    Bind(frame, n.Name!.Name);
                    break;
                case InterfaceDeclaration i:
                    frame.Types.Add(i.Name.Name);
                    break;
                case TypeAliasDeclaration t:
                    frame.Types.Add(t.Name.Name);
                    break;
                case VariableStatement v when v.List.Kind != VariableKind.Var:
                    // an exported variable of a namespace is a property only, never a local
                    if (frame.Inside is null || !v.IsExported || v.IsAmbient)
                    {
                        foreach (var name in DeclaredNames(v))
                        {
                            Bind(frame, name);
                        }
                    }

                    break;
                case ImportAliasDeclaration a:
                    if (frame.Inside is null || !a.IsExported)
                    {
                        Bind(frame, a.Name.Name);
                    }

                    break;
                case Declaration d and (FunctionDeclaration or ClassDeclaration or EnumDeclaration):
                    foreach (var name in DeclaredNames(d))
                    {
                        Bind(frame, name);
                    }

                    break;
                case ImportDeclaration imp:
                    if (imp.DefaultName is not null)
                    {
                        Bind(frame, imp.DefaultName.Name);
                    }

                    if (imp.NamespaceName is not null)
                    {
                        Bind(frame, imp.NamespaceName.Name);
                    }

                    foreach (var spec in imp.Named)
                    {
                        Bind(frame, spec.Local.Name);
                    }

                    break;
            }
        }
    }

    /// <summary>Binds a name; a binding that collides with an enclosing namespace's object renames that object.</summary>
    private static void Bind(Frame frame, string name)
    {
        frame.Locals.Add(name);
        for (var f = frame; f is not null; f = f.Parent)
        {
            if (f.Inside is { } ns && ns.Name!.Name == name)
            {
                ns.ObjectName = Lowering.LoweringHooks.NamespaceObject + name;
            }
        }
    }

    private static void HoistVars(IReadOnlyList<Statement> statements, Frame frame)
    {
        var pending = new Stack<Node>(statements.Reverse());
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            switch (node)
            {
                case VariableStatement v when v.List.Kind == VariableKind.Var:
                    if (frame.Inside is null || !v.IsExported || v.IsAmbient)
                    {
                        foreach (var name in DeclaredNames(v))
                        {
                            Bind(frame, name);
                        }
                    }

                    break;
                case VariableDeclarationList { Kind: VariableKind.Var } list:
                    foreach (var decl in list.Declarations)
                    {
                        foreach (var id in PatternNames(decl.Name))
                        {
                            Bind(frame, id.Name);
                        }
                    }

                    break;
                case Block or IfStatement or ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement
                    or LabeledStatement or TryStatement or CatchClause or SwitchStatement or SwitchCase or WithStatement:
                    SyntaxWalk.ForEachChild(node, pending.Push);
                    break;
            }
        }
    }

    // ---------- import aliases ----------

    private static void MarkAliases(IReadOnlyList<Statement> statements, Frame frame)
    {
        foreach (var s in statements)
        {
            if (s is ImportAliasDeclaration a)
            {
                a.HasRuntimeValue = !a.IsTypeOnly && (a.Reference is null || NamesValue(a.Reference, frame));
            }
        }
    }

    /// <summary>False when the dotted name can be seen to lead to a type or to a namespace holding only types.</summary>
    private static bool NamesValue(Expression reference, Frame frame)
    {
        var parts = new List<string>();
        var e = reference;
        while (e is QualifiedName q)
        {
            parts.Add(q.Right.Name);
            e = q.Left;
        }

        string first = ((Identifier)e).Name;
        parts.Reverse();
        Info? info = null;
        for (var f = frame; f is not null && info is null; f = f.Parent)
        {
            if (f.Namespaces.TryGetValue(first, out info) || f.Exports?.Children.TryGetValue(first, out info) == true)
            {
                break;
            }

            if (f.Locals.Contains(first) || f.Exports?.Values.Contains(first) == true)
            {
                return true;
            }

            if (f.Types.Contains(first))
            {
                return false;
            }
        }

        if (info is null)
        {
            return true;
        }

        for (int i = 0; i < parts.Count; i++)
        {
            if (info.Children.TryGetValue(parts[i], out var child))
            {
                info = child;
            }
            else
            {
                return info.Values.Contains(parts[i]) || !info.Types.Contains(parts[i]);
            }
        }

        return info.Instantiated;
    }

    // ---------- references ----------

    private static void Reference(Identifier id, Frame frame)
    {
        for (var f = frame; f is not null; f = f.Parent)
        {
            if (f.Locals.Contains(id.Name))
            {
                return;
            }

            if (f.Exports?.Values.Contains(id.Name) == true)
            {
                id.NamespaceQualifier = f.Block;
                return;
            }
        }
    }

    private void Walk(Node node, Frame frame)
    {
        DeepSource.Check();
        switch (node)
        {
            case Identifier id:
                Reference(id, frame);
                return;
            case TypeNode or TypeParameter or QualifiedName or InterfaceDeclaration or TypeAliasDeclaration or PrivateIdentifier or MetaProperty
                or ImportDeclaration or ExportNamedDeclaration or ExportAllDeclaration or NamespaceExportDeclaration or BreakStatement or ContinueStatement:
                return;
            case MemberExpression m:
                Walk(m.Object, frame);
                return;
            case LabeledStatement l:
                Walk(l.Body, frame);
                return;
            case ObjectBindingPattern or ArrayBindingPattern:
                WalkPattern((Expression)node, frame);
                return;
            case VariableDeclarator v:
                WalkPattern(v.Name, frame);
                if (v.Initializer is not null)
                {
                    Walk(v.Initializer, frame);
                }

                return;
            case Parameter p:
                foreach (var d in p.Decorators)
                {
                    Walk(d, frame);
                }

                WalkPattern(p.Name, frame);
                if (p.Initializer is not null)
                {
                    Walk(p.Initializer, frame);
                }

                return;
            case VariableStatement { List: var list } v when frame.Inside is not null && v.IsExported && !v.IsAmbient:
                // `export const a = 1` in a namespace writes the property, so its names are references too
                foreach (var decl in list.Declarations)
                {
                    foreach (var id in PatternNames(decl.Name))
                    {
                        id.NamespaceQualifier = frame.Inside;
                    }
                }

                break;
            case NamespaceDeclaration n:
                WalkNamespace(n, frame);
                return;
            case ImportAliasDeclaration a:
                if (a.Reference is not null && !a.IsAmbient)
                {
                    var e = a.Reference;
                    while (e is QualifiedName q)
                    {
                        e = q.Left;
                    }

                    Reference((Identifier)e, frame);
                }

                if (frame.Inside is not null && a.IsExported)
                {
                    a.Name.NamespaceQualifier = frame.Inside;
                }

                return;
            case FunctionDeclaration f:
                WalkFunction(f.Parameters, f.Body, null, frame);
                return;
            case FunctionExpression f:
                WalkFunction(f.Parameters, f.Body, f.Name, frame);
                return;
            case ArrowFunction f:
                WalkFunction(f.Parameters, f.Body, null, frame);
                return;
            case MethodDeclaration m:
                WalkMember(m.Decorators, m.Name, frame);
                WalkFunction(m.Parameters, m.Body, null, frame);
                return;
            case AccessorDeclaration m:
                WalkMember(m.Decorators, m.Name, frame);
                WalkFunction(m.Parameters, m.Body, null, frame);
                return;
            case ConstructorDeclaration c:
                WalkFunction(c.Parameters, c.Body, null, frame);
                return;
            case StaticBlock s:
                WalkFunction([], s.Body, null, frame);
                return;
            case PropertyDeclaration p:
                WalkMember(p.Decorators, p.Name, frame);
                if (p.Initializer is not null)
                {
                    Walk(p.Initializer, frame);
                }

                return;
            case PropertyAssignment p:
                WalkMember(p.Decorators, p.Name, frame);
                Walk(p.Value, frame);
                return;
            case EnumDeclaration e:
                var members = new Frame(frame);
                foreach (var m in e.Members)
                {
                    if (m.Name is Identifier i)
                    {
                        members.Locals.Add(i.Name);
                    }
                }

                foreach (var m in e.Members)
                {
                    if (m.Initializer is not null)
                    {
                        Walk(m.Initializer, members);
                    }
                }

                return;
            case ClassDeclaration c:
                SyntaxWalk.ForEachChild(c, child =>
                {
                    if (!ReferenceEquals(child, c.Name))
                    {
                        Walk(child, frame);
                    }
                });
                return;
            case ClassExpression c:
                var named = new Frame(frame);
                if (c.Name is not null)
                {
                    Bind(named, c.Name.Name);
                }

                SyntaxWalk.ForEachChild(c, child =>
                {
                    if (!ReferenceEquals(child, c.Name))
                    {
                        Walk(child, named);
                    }
                });
                return;
            case Block b:
                WalkList(b.Statements, frame);
                return;
            case SwitchStatement s:
                Walk(s.Discriminant, frame);
                var cases = new Frame(frame);
                var all = s.Cases.SelectMany(c => c.Consequent).ToList();
                Declare(all, cases);
                foreach (var c in s.Cases)
                {
                    SyntaxWalk.ForEachChild(c, child => Walk(child, cases));
                }

                return;
            case ForStatement or ForInStatement or ForOfStatement:
                var head = new Frame(frame);
                if ((node switch { ForStatement f => f.Init, ForInStatement f => f.Left, ForOfStatement f => f.Left, _ => null }) is VariableDeclarationList loop
                    && loop.Kind != VariableKind.Var)
                {
                    foreach (var decl in loop.Declarations)
                    {
                        foreach (var id in PatternNames(decl.Name))
                        {
                            Bind(head, id.Name);
                        }
                    }
                }

                SyntaxWalk.ForEachChild(node, child => Walk(child, head));
                return;
            case CatchClause c:
                var caught = new Frame(frame);
                if (c.Param is not null)
                {
                    foreach (var id in PatternNames(c.Param))
                    {
                        Bind(caught, id.Name);
                    }

                    WalkPattern(c.Param, caught);
                }

                Walk(c.Body, caught);
                return;
        }

        SyntaxWalk.ForEachChild(node, child => Walk(child, frame));
    }

    private void WalkMember(IReadOnlyList<Decorator> decorators, Node name, Frame frame)
    {
        foreach (var d in decorators)
        {
            Walk(d, frame);
        }

        if (name is ComputedPropertyName c)
        {
            Walk(c.Expression, frame);
        }
    }

    /// <summary>The defaults and computed keys of a binding pattern; the names themselves are bindings.</summary>
    private void WalkPattern(Expression pattern, Frame frame)
    {
        DeepSource.Check();
        var elements = pattern switch
        {
            ObjectBindingPattern o => o.Elements,
            ArrayBindingPattern a => (IEnumerable<BindingElement?>)a.Elements,
            _ => [],
        };
        foreach (var el in elements)
        {
            if (el is null)
            {
                continue;
            }

            if (el.PropertyName is ComputedPropertyName c)
            {
                Walk(c.Expression, frame);
            }

            if (el.Initializer is not null)
            {
                Walk(el.Initializer, frame);
            }

            WalkPattern(el.Name, frame);
        }
    }

    private void WalkList(IReadOnlyList<Statement> statements, Frame parent)
    {
        var frame = new Frame(parent);
        Collect(statements, null);
        Declare(statements, frame);
        MarkAliases(statements, frame);
        foreach (var s in statements)
        {
            Walk(s, frame);
        }
    }

    private void WalkFunction(IReadOnlyList<Parameter> parameters, Node? body, Identifier? name, Frame parent)
    {
        var frame = new Frame(parent);
        if (name is not null)
        {
            Bind(frame, name.Name);
        }

        foreach (var p in parameters)
        {
            foreach (var id in PatternNames(p.Name))
            {
                Bind(frame, id.Name);
            }
        }

        var statements = (body as Block)?.Statements;
        if (statements is not null)
        {
            Collect(statements, null);
            Declare(statements, frame);
            HoistVars(statements, frame);
            MarkAliases(statements, frame);
        }

        foreach (var p in parameters)
        {
            Walk(p, frame);
        }

        if (statements is not null)
        {
            foreach (var s in statements)
            {
                Walk(s, frame);
            }
        }
        else if (body is not null)
        {
            Walk(body, frame);
        }
    }

    private void WalkNamespace(NamespaceDeclaration n, Frame parent)
    {
        if (!IsNamed(n))
        {
            // `declare global` and quoted modules are ambient: they hold nothing that runs
            return;
        }

        // a namespace somewhere TypeScript does not allow one was not collected with its siblings
        if (!_infos.ContainsKey(n))
        {
            Collect([n], null);
        }

        var exports = new Frame(parent) { Block = n, Exports = _infos[n] };
        var inside = new Frame(exports) { Inside = n };
        n.ObjectName = n.Name!.Name;
        Declare(n.Body!, inside);
        HoistVars(n.Body!, inside);
        MarkAliases(n.Body!, inside);
        foreach (var s in n.Body!)
        {
            Walk(s, inside);
        }
    }
}
