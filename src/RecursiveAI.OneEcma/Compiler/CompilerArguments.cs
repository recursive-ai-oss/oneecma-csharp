using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

internal sealed partial class Compiler
{
    /// <summary>
    /// True when an arrow function inside <paramref name="fn"/> mentions <c>arguments</c>, which is then the object of
    /// <paramref name="fn"/> (ECMA-262 10.2.11) and read in another frame. Otherwise the object need not exist until the function's own
    /// code asks for more than <c>arguments.length</c>, <c>arguments[x]</c> or <c>apply</c> with it.
    /// </summary>
    private static bool ArrowReadsArguments(FunctionNode fn)
    {
        var todo = new Stack<Node>();
        var children = new List<Node?>();
        todo.Push(fn.Body);
        while (todo.Count > 0)
        {
            Node node = todo.Pop();
            if (node is FunctionNode inner)
            {
                if (inner.IsArrow && inner.UsesArguments)
                {
                    return true;
                }

                continue;
            }

            children.Clear();
            NodeShape.Children(node, children);
            foreach (Node? child in children)
            {
                if (child is not null)
                {
                    todo.Push(child);
                }
            }
        }

        return false;
    }

    private static bool IsApplyOfArguments(CallExpression call) =>
        !call.IsOptional && call.Callee is MemberExpression { Computed: false, IsOptional: false, Property: Identifier { Name: "apply" } }
        && call.Arguments.Count == 2 && call.Arguments[0] is not SpreadElement && call.Arguments[1] is Identifier { Name: "arguments" };
}
