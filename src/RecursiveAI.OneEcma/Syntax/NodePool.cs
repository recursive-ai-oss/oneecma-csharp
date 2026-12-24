using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>
/// The parser's source of nodes, scopes and the state that goes with them. When a function body is left out of the tree, everything
/// made while reading it is discarded at once, so the parser hands the same objects out again for what it reads next: checking a body
/// then allocates next to nothing. It works like a stack: <see cref="Open"/> marks where a body starts and <see cref="Release"/> takes
/// back all that was handed out since. Outside a body that may be left out, every object is new and none is remembered.
/// </summary>
/// <remarks>
/// Sound only while nothing outside a discarded body keeps a reference into it. Anything that must outlive the body (the stub that
/// replaces it, a set that remembers nodes by identity) is made with <see langword="new"/>.
/// </remarks>
internal sealed partial class NodePool
{
    private const int LongestArray = 16;

    /// <summary>The pool of a parse that keeps every body. It is shared, and nothing writes to it.</summary>
    internal static readonly NodePool Off = new() { Enabled = false };

    private abstract class Shelf
    {
        /// <summary>How many of the shelf's objects are in use; those after them are free.</summary>
        internal int Used;
        internal byte Id;
    }

    // Kept in chunks: one array grown by doubling would allocate twice what it holds.
    private sealed class Shelf<T> : Shelf
        where T : class
    {
        private const int Chunk = 512;

        private T[][] _chunks = [new T[8]];
        private int _count;

        internal T? Take()
        {
            if (Used == _count)
            {
                return null;
            }

            int i = Used++;
            return _chunks[i / Chunk][i % Chunk];
        }

        internal T Put(T item)
        {
            int chunk = _count / Chunk;
            int at = _count % Chunk;
            if (chunk == _chunks.Length)
            {
                Array.Resize(ref _chunks, chunk * 2);
            }

            T[]? items = _chunks[chunk];
            if (items is null)
            {
                _chunks[chunk] = items = new T[Chunk];
            }
            else if (at == items.Length)
            {
                // Only the first chunk starts small: most sources need few nodes of most kinds.
                Array.Resize(ref _chunks[chunk], at * 2);
                items = _chunks[chunk];
            }

            items[at] = item;
            _count++;
            Used++;
            return item;
        }
    }

    private readonly List<Shelf> _shelves = [];

    // The shelf of every object handed out inside an open body, in order.
    private byte[] _log = [];
    private int _logged;

    /// <summary>How many function bodies are open that may be left out.</summary>
    private int Depth;

    /// <summary>False for a parse that keeps every body.</summary>
    internal bool Enabled { get; init; }

    /// <summary>Marks the start of a function body; the result goes to <see cref="Release"/> if the body is left out.</summary>
    internal int Open()
    {
        if (!Enabled)
        {
            return -1;
        }

        Depth++;
        return _logged;
    }

    internal void Close()
    {
        if (Enabled)
        {
            Depth--;
        }
    }

    /// <summary>Takes back everything handed out since <paramref name="mark"/>. The caller must hold no reference to any of it.</summary>
    internal void Release(int mark)
    {
        if (mark < 0)
        {
            return;
        }

        while (_logged > mark)
        {
            _shelves[_log[--_logged]].Used--;
        }
    }

    private Shelf<T> Add<T>(out Shelf<T> field)
        where T : class
    {
        field = new Shelf<T> { Id = checked((byte)_shelves.Count) };
        _shelves.Add(field);
        return field;
    }

    private void Note(Shelf shelf)
    {
        if (_logged == _log.Length)
        {
            Array.Resize(ref _log, Math.Max(256, _logged * 2));
        }

        _log[_logged++] = shelf.Id;
    }

    private Shelf<Node[]>?[]? _nodeArrays;
    private Shelf<VariableDeclarator[]>?[]? _declaratorArrays;

    internal Node[] Nodes(List<Node> list) => list.Count == 0 ? [] : Depth == 0 || list.Count > LongestArray ? list.ToArray() : Fill(_nodeArrays ??= new Shelf<Node[]>?[LongestArray + 1], list);

    internal VariableDeclarator[] Declarators(List<VariableDeclarator> list) =>
        list.Count == 0 ? [] : Depth == 0 || list.Count > LongestArray ? list.ToArray() : Fill(_declaratorArrays ??= new Shelf<VariableDeclarator[]>?[LongestArray + 1], list);

    private T[] Fill<T>(Shelf<T[]>?[] byLength, List<T> list)
    {
        Shelf<T[]> shelf = byLength[list.Count] ?? Add(out byLength[list.Count]!);
        Note(shelf);
        T[] array = shelf.Take() ?? shelf.Put(new T[list.Count]);
        list.CopyTo(array);
        return array;
    }

    private Shelf<Scope>? _scopes;
    private Shelf<Binding>? _bindings;
    private Shelf<FnState>? _functions;

    internal Scope Scope(ScopeKind kind, Scope? parent, int start)
    {
        if (Depth == 0)
        {
            return new Scope(kind, parent, start);
        }

        Shelf<Scope> shelf = _scopes ?? Add(out _scopes);
        Note(shelf);
        if (shelf.Take() is { } scope)
        {
            scope.Reset(kind, parent, start);
            return scope;
        }

        return shelf.Put(new Scope(kind, parent, start));
    }

    internal Binding Binding(string name, BindingKind kind, Span span, Scope scope)
    {
        if (Depth == 0)
        {
            return new Binding(name, kind, span, scope);
        }

        Shelf<Binding> shelf = _bindings ?? Add(out _bindings);
        Note(shelf);
        if (shelf.Take() is { } binding)
        {
            binding.Reset(name, kind, span, scope);
            return binding;
        }

        return shelf.Put(new Binding(name, kind, span, scope));
    }

    internal FnState Function()
    {
        if (Depth == 0)
        {
            return new FnState();
        }

        Shelf<FnState> shelf = _functions ?? Add(out _functions);
        Note(shelf);
        if (shelf.Take() is { } function)
        {
            function.Reset();
            return function;
        }

        return shelf.Put(new FnState());
    }
}
