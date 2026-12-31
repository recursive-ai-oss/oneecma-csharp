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

        if (FreeNames(fn) is { } free)
        {
            (_fn.CalledInPlace ??= []).Add((fn, free));
        }
    }

    // Every name the function may look up outside itself, or null when it is not one to consider: a function or class inside it
    // could name anything, a private name needs its class, and in a parameter list a name can mean something else than in the body. So each node is read for at
    // most one function, and the walk is linear in the source.
    private static HashSet<string>? FreeNames(FunctionNode fn)
    {
        if (!fn.HasSimpleParameterList || fn.Body is not BlockStatement body || (fn.Lazy is not null && body.Body.Count == 0))
        {
            return null;
        }

        var free = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(Node Node, Scope Scope)>();
        var children = new List<Node?>();
        pending.Push((body, fn.Scope));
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
                    if (id.Name != "arguments" && !DeclaredWithin(scope, fn.Scope, id.Name))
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
