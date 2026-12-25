using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

internal sealed partial class Compiler
{
    /// <summary>
    /// True when the body of <paramref name="fn"/> only reads <c>arguments.length</c> and <c>arguments[x]</c> and passes <c>arguments</c> as
    /// the second argument of a call to something named <c>apply</c>, so the object (ECMA-262 10.4.4) need not exist until one of those
    /// turns out to need it at run time. An arrow function that mentions <c>arguments</c> rules the function out; other functions have
    /// their own.
    /// </summary>
    private static bool OnlyReadsArguments(FunctionNode fn)
    {
        var todo = new Stack<(Node Node, bool Target)>();
        var children = new List<Node?>();
        todo.Push((fn.Body, false));
        while (todo.Count > 0)
        {
            (Node node, bool target) = todo.Pop();
            switch (node)
            {
                case Identifier { Name: "arguments" }:
                    return false;
                // A block function named "arguments" assigns to the binding when it is evaluated (B.3.2.1).
                case FunctionDeclaration { IsAnnexBHoisted: true, Function.Id.Name: "arguments" }:
                    return false;
                case FunctionNode inner:
                    if (inner.IsArrow && inner.UsesArguments)
                    {
                        return false;
                    }

                    continue;
                case MemberExpression { Object: Identifier { Name: "arguments" } } m:
                    if (target || m.IsOptional || (!m.Computed && m.Property is not Identifier { Name: "length" }))
                    {
                        return false;
                    }

                    if (m.Computed)
                    {
                        todo.Push((m.Property, false));
                    }

                    continue;
                case MemberExpression m:
                    todo.Push((m.Object, false));
                    if (m.Computed || m.Property is not Identifier)
                    {
                        todo.Push((m.Property, false));
                    }

                    continue;
                case CallExpression call:
                    todo.Push((call.Callee, true));
                    int plain = IsApplyOfArguments(call) ? call.Arguments.Count - 1 : call.Arguments.Count;
                    for (int i = 0; i < plain; i++)
                    {
                        todo.Push((call.Arguments[i], false));
                    }

                    continue;
            }

            children.Clear();
            NodeShape.Children(node, children);

            // Everything a write, delete or call would act on: its member expressions need the real object.
            bool targets = node is UpdateExpression or UnaryExpression { Operator: UnaryOp.Delete } or TaggedTemplate or ArrayPattern or ObjectPattern or AssignmentPattern or RestElement
                || (target && node is Property or ChainExpression);
            Node? left = node switch
            {
                AssignmentExpression a => a.Left,
                ForInStatement f => f.Left,
                ForOfStatement f => f.Left,
                _ => null,
            };
            foreach (Node? child in children)
            {
                if (child is not null)
                {
                    todo.Push((child, targets || ReferenceEquals(child, left)));
                }
            }
        }

        return true;
    }

    private static bool IsApplyOfArguments(CallExpression call) =>
        !call.IsOptional && call.Callee is MemberExpression { Computed: false, IsOptional: false, Property: Identifier { Name: "apply" } }
        && call.Arguments.Count == 2 && call.Arguments[0] is not SpreadElement && call.Arguments[1] is Identifier { Name: "arguments" };
}
