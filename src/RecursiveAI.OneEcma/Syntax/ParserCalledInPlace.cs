using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

// A function expression called where it stands, `function (a) { ... }(x)`, inside another function. When nothing in it names a
// binding of that function, the closure does not have to hold the function's environments: it holds what the function itself closed
// over. The environments are then not captured, so a finished call reuses them. No script can inspect what a closure holds, so only
// the memory used differs.
internal sealed partial class Parser
{
    // The starts of the function expressions that hold nothing of the function around them, for later parses of single bodies.
    private HashSet<int>? _detached;

    // What FreeNames found in bodies that were left out of the tree, by where the function starts, until the call is read.
    private Dictionary<int, HashSet<string>?>? _leftOutFree;

    private void NoteCalledInPlace(Node callee)
    {
        if (callee is not FunctionNode { IsArrow: false, IsAsync: false, IsGenerator: false, HasDirectEval: false, Flavor: FunctionFlavor.Normal } fn
            || (fn.Id is not null && !fn.SelfNameUnused))
        {
            return;
        }

        if (_reparsing)
        {
            fn.Detached = _lazyBodies!.Detached?.Contains(fn.Start) == true;
            return;
        }

        // A body that was left out has been read for this already, while it was still there.
        HashSet<string>? free = null;
        if (_leftOutFree?.Remove(fn.Start, out free) != true && fn.Body is BlockStatement body
            && (fn.Lazy is null || body.Body.Count > 0))
        {
            free = FreeNames(body, fn.Scope);
        }

        // Also for a set read early: in a parameter list a name can mean something else than in the body.
        if (free is not null && fn.HasSimpleParameterList)
        {
            (_fn.CalledInPlace ??= []).Add((fn, free));
        }
    }

    // Called before the body of a function expression is left out, which is the last time its names can be read. Only one that
    // may be called where it stands is read. The current token is the one after the body.
    private void NoteLeftOut(int start, BlockStatement body, Scope scope)
    {
        if (Is(TokenType.LParen) || (Is(TokenType.RParen) && CallFollows(_tok.Start)))
        {
            (_leftOutFree ??= [])[start] = FreeNames(body, scope);
        }
    }

    // Whether the next thing after the closing parentheses and comments at `i` opens an argument list. Read from the text, so
    // that the token reader is not asked to guess what an unread '/' starts.
    private bool CallFollows(int i)
    {
        while (i < _s.Length)
        {
            char c = _s[i];
            if (c == ')' || c == '\uFEFF' || char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < _s.Length && _s[i + 1] == '*')
            {
                int end = _s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? _s.Length : end + 2;
            }
            else if (c == '/' && i + 1 < _s.Length && _s[i + 1] == '/')
            {
                int end = _s.AsSpan(i).IndexOfAny("\n\r\u2028\u2029");
                i = end < 0 ? _s.Length : i + end;
            }
            else
            {
                return c == '(';
            }
        }

        return false;
    }

    // Every name the function may look up outside itself, or null when it is not one to consider: a function or class inside it
    // could name anything, a private name needs its class, and in a parameter list a name can mean something else than in the body. So each node is read for at
    // most one function, and the walk is linear in the source.
    private static HashSet<string>? FreeNames(BlockStatement body, Scope function)
    {
        var free = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(Node Node, Scope Scope)>();
        var children = new List<Node?>();
        pending.Push((body, function));
        while (pending.TryPop(out (Node Node, Scope Scope) next))
        {
            (Node node, Scope scope) = next;
            children.Clear();
            switch (node)
            {
                // A private name is found by the class around it, which the function may be moved out of.
                case FunctionNode or ClassNode or PrivateIdentifier:
                    return null;
                case Identifier id:
                    // The function has its own `arguments`.
                    if (id.Name != "arguments" && !DeclaredWithin(scope, function, id.Name))
                    {
                        free.Add(id.Name);
                    }

                    continue;
                case MemberExpression { Computed: false } member:
                    children.Add(member.Object);
                    if (member.Property is PrivateIdentifier)
                    {
                        children.Add(member.Property);
                    }

                    break;
                case Property { Computed: false, Shorthand: false } property:
                    children.Add(property.Value);
                    break;
                case SwitchStatement choice:
                    // The discriminant is outside the scope of the case block.
                    pending.Push((choice.Discriminant, scope));
                    NodeShape.Children(node, children);
                    children.Remove(choice.Discriminant);
                    scope = choice.Scope;
                    break;
                default:
                    NodeShape.Children(node, children);
                    scope = node switch
                    {
                        BlockStatement block => block.Scope,
                        ForStatement loop => loop.Scope,
                        ForInStatement loop => loop.Scope,
                        ForOfStatement loop => loop.Scope,
                        CatchClause handler => handler.Scope,
                        _ => null,
                    } ?? scope;
                    break;
            }

            foreach (Node? child in children)
            {
                if (child is not null)
                {
                    pending.Push((child, scope));
                }
            }
        }

        return free;
    }

    private static bool DeclaredWithin(Scope? scope, Scope function, string name)
    {
        for (; scope is not null; scope = scope.Parent)
        {
            if (scope.Lookup(name) is not null)
            {
                return true;
            }

            if (ReferenceEquals(scope, function))
            {
                break;
            }
        }

        return false;
    }

    // Called when the function around has been read, so all it declares is known, and before any of its body is left out.
    private void SettleCalledInPlace(FnState fn, Scope scope)
    {
        if (fn.CalledInPlace is not { } called)
        {
            return;
        }

        fn.CalledInPlace = null;

        // A direct eval can add a name at run time, and `with` can answer for any name.
        if (scope.ContainsDirectEval || scope.ContainsWith)
        {
            return;
        }

        var declared = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Scope>();
        pending.Push(scope);
        while (pending.TryPop(out Scope? next))
        {
            foreach (Binding binding in next.Bindings)
            {
                declared.Add(binding.Name);
            }

            foreach (Scope child in next.ChildScopes)
            {
                if (child.Kind != ScopeKind.Function)
                {
                    pending.Push(child);
                }
            }
        }

        foreach ((FunctionNode callee, HashSet<string> free) in called)
        {
            if (LiesDirectlyIn(callee.Scope, scope) && !free.Overlaps(declared))
            {
                callee.Detached = true;
                (_detached ??= []).Add(callee.Start);
                if (_lazyBodies is { } bodies)
                {
                    bodies.Detached = _detached;
                }
            }
        }
    }

    // False for one written in the parameters of an arrow function, which were read before anyone knew they were parameters.
    private static bool LiesDirectlyIn(Scope inner, Scope function)
    {
        for (Scope? scope = inner.Parent; scope is not null; scope = scope.Parent)
        {
            if (ReferenceEquals(scope, function))
            {
                return true;
            }

            if (scope.Kind is ScopeKind.Function or ScopeKind.ClassStaticBlock or ScopeKind.ClassFieldInitializer)
            {
                break;
            }
        }

        return false;
    }
}
