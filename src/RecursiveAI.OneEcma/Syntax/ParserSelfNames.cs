namespace RecursiveAI.OneEcma.Syntax;

// Whether a named function expression ever says its own name. If it does not, nothing can tell whether the scope that binds the
// name (ECMA-262 15.2.5 InstantiateOrdinaryFunctionExpression) exists, and the compiler leaves it out.
internal sealed partial class Parser
{
    // The names of the named function expressions read so far, each with the number of the last identifier node that spelled it.
    // Any identifier counts, a property name too: that only keeps a scope which could have been left out.
    private Dictionary<string, int>? _selfNames;
    private int _selfNameUses;

    // The starts of the function expressions that do not, for the parses of single bodies that follow: those step over the bodies
    // left out inside, so only the first parse reads everything.
    private HashSet<int>? _unusedSelfNames;

    private Identifier Id(int start, int end, string name)
    {
        if (_selfNames is { } names && names.ContainsKey(name))
        {
            names[name] = ++_selfNameUses;
        }

        return _nodes.Identifier(start, end, name);
    }

    private int TrackSelfName(string name)
    {
        (_selfNames ??= new Dictionary<string, int>(StringComparer.Ordinal)).TryAdd(name, 0);
        return _selfNameUses;
    }

    private bool SelfNameUnused(int start, FunctionNode fn, int mark)
    {
        if (_reparsing)
        {
            return _lazyBodies!.UnusedSelfNames?.Contains(start) == true;
        }

        // A direct eval, here or in a function inside, can name anything.
        if (fn.Scope.ContainsDirectEval || _selfNames![fn.Id!.Name] > mark)
        {
            return false;
        }

        (_unusedSelfNames ??= []).Add(start);
        if (_lazyBodies is { } bodies)
        {
            bodies.UnusedSelfNames = _unusedSelfNames;
        }

        return true;
    }
}
