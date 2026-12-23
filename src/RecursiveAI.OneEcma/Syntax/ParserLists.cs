namespace RecursiveAI.OneEcma.Syntax;

// A node list is built in a borrowed list and kept in the tree as an array of exactly its length: a list of its own per node
// would be an object and an array with spare room for each call, block and literal in the source.
internal sealed partial class Parser
{
    private const int KeptListCapacity = 1024;

    [ThreadStatic]
    private static Stack<List<Node>>? _spareLists;

    private static List<Node> RentNodes() => _spareLists is { Count: > 0 } spare ? spare.Pop() : [];

    /// <summary>The nodes of <paramref name="list"/> as an array, giving the list back.</summary>
    private static Node[] TakeNodes(List<Node> list)
    {
        Node[] nodes = list.Count == 0 ? [] : list.ToArray();
        ReturnNodes(list);
        return nodes;
    }

    private static void ReturnNodes(List<Node> list)
    {
        list.Clear();
        if (list.Capacity <= KeptListCapacity)
        {
            (_spareLists ??= new()).Push(list);
        }
    }

    [ThreadStatic]
    private static Stack<List<Identifier>>? _spareNames;

    private static List<Identifier> RentIdentifiers() => _spareNames is { Count: > 0 } spare ? spare.Pop() : [];

    private static void ReturnIdentifiers(List<Identifier> list)
    {
        list.Clear();
        if (list.Capacity <= KeptListCapacity)
        {
            (_spareNames ??= new()).Push(list);
        }
    }
}
