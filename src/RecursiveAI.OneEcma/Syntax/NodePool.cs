namespace RecursiveAI.OneEcma.Syntax;

/// <summary>
/// Where the parser gets its nodes, lists, scopes and bindings. When a function body is left out of the tree, everything made
/// while reading it is dead, and is handed out again for the source that follows: checking a body costs no memory of its own.
/// </summary>
internal sealed partial class NodePool
{
    // Null when nothing is ever dropped, which is every parse but the engine's.
    private List<object>? _made;
    private Stack<Node>?[]? _nodes;
    private Stack<List<Node>>? _nodeLists;
    private Stack<List<Expression>>? _expressionLists;
    private Stack<List<VariableDeclarator>>? _declaratorLists;
    private Stack<List<Identifier>>? _identifierLists;
    private Stack<Scope>? _scopes;
    private Stack<Binding>? _bindings;

    internal NodePool(bool reusing)
    {
        if (reusing)
        {
            _made = new(256);
            _nodes = new Stack<Node>?[Enum.GetValues<NodeKind>().Length];
        }
    }

    /// <summary>Ends reuse when the parse is over, so that what the tree still refers to holds nothing alive.</summary>
    internal void Close()
    {
        _made = null;
        _nodes = null;
        _nodeLists = null;
        _expressionLists = null;
        _declaratorLists = null;
        _identifierLists = null;
        _scopes = null;
        _bindings = null;
    }

    /// <summary>A point to <see cref="Release"/> back to.</summary>
    internal int Mark => _made?.Count ?? 0;

    /// <summary>Takes back everything made since <paramref name="mark"/>; nothing may still refer to it.</summary>
    internal void Release(int mark)
    {
        if (_made is null)
        {
            return;
        }

        for (int i = mark; i < _made.Count; i++)
        {
            switch (_made[i])
            {
                case Node n:
                    (_nodes![(int)n.Kind] ??= new()).Push(n);
                    break;
                case Scope s:
                    (_scopes ??= new()).Push(s);
                    break;
                case Binding b:
                    (_bindings ??= new()).Push(b);
                    break;
                case List<Node> l:
                    l.Clear();
                    (_nodeLists ??= new()).Push(l);
                    break;
                case List<Expression> l:
                    l.Clear();
                    (_expressionLists ??= new()).Push(l);
                    break;
                case List<VariableDeclarator> l:
                    l.Clear();
                    (_declaratorLists ??= new()).Push(l);
                    break;
                case List<Identifier> l:
                    l.Clear();
                    (_identifierLists ??= new()).Push(l);
                    break;
            }
        }

        _made.RemoveRange(mark, _made.Count - mark);
    }

    private Node? Take(NodeKind kind) => _nodes is not null && _nodes[(int)kind] is { Count: > 0 } free ? free.Pop() : null;

    private void Track(object made) => _made?.Add(made);

    private List<T> Rent<T>(Stack<List<T>>? free)
    {
        List<T> list = free is { Count: > 0 } ? free.Pop() : [];
        Track(list);
        return list;
    }

    internal List<Node> Nodes() => Rent(_nodeLists);

    internal List<Node?> NodesOrHoles() => Nodes()!;

    internal List<Expression> Expressions() => Rent(_expressionLists);

    internal List<VariableDeclarator> Declarators() => Rent(_declaratorLists);

    internal List<Identifier> Identifiers() => Rent(_identifierLists);

    internal Scope Scope(ScopeKind kind, Scope? parent, int start)
    {
        Scope scope;
        if (_scopes is { Count: > 0 })
        {
            scope = _scopes.Pop();
            scope.Reset(kind, parent, start);
        }
        else
        {
            scope = new Scope(kind, parent, start) { Pool = _made is null ? null : this };
        }

        Track(scope);
        return scope;
    }

    internal Binding Binding(string name, BindingKind kind, Text.Span span, Scope scope)
    {
        Binding binding;
        if (_bindings is { Count: > 0 })
        {
            binding = _bindings.Pop();
            binding.Reset(name, kind, span, scope);
        }
        else
        {
            binding = new Binding(name, kind, span, scope);
        }

        Track(binding);
        return binding;
    }
}
