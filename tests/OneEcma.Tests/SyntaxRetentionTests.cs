using System.Reflection;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>After code has been compiled, an engine holds the syntax trees of the functions still to be compiled and no others.</summary>
public sealed class SyntaxRetentionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AFunctionNotYetCalledDoesNotKeepTheRestOfTheScript()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            """
            function retention_outer() {
              function retention_ran() { var x = 1; return x; }
              let y = 2;
              { function retention_inBlock() { return y; } retention_inBlock(); }
              function retention_never() { return y; }
              retention_ran();
              return retention_never;
            }
            var retention_kept = retention_outer();
            function retention_after() { return 0; }
            retention_after();
            """, cancellationToken: Ct);

        // "retention_never" has not been called: its tree alone is still needed.
        Assert.Equal(["retention_never"], Held(engine));
        Assert.Equal(2, engine.Evaluate("retention_kept()", cancellationToken: Ct).AsNumber);
        Assert.Empty(Held(engine));
    }

    [Fact]
    public void RunningATreeLeavesTheCallersTreeAsItWas()
    {
        const string text = "function f() { function g() {} return g; } f();";
        ParseResult parsed = JsParser.Parse(text, cancellationToken: Ct);
        var declaration = (FunctionDeclaration)parsed.Program.Body[0];
        Scope? around = declaration.Function.Scope.Parent;
        Assert.NotNull(around);

        new ScriptEngine().Evaluate(parsed.Program, new SourceText(text, "t.js"), Ct);

        Assert.Same(around, declaration.Function.Scope.Parent);
    }

    // The walk can reach what other tests running at the same time hold, through objects the process shares, so the script's
    // functions are told apart by their names.
    private static IEnumerable<string> Held(ScriptEngine engine) =>
        FunctionNodes(engine).Select(f => f.Id?.Name ?? "").Where(n => n.StartsWith("retention_", StringComparison.Ordinal));

    // Every function node the engine still reaches.
    private static List<FunctionNode> FunctionNodes(object root)
    {
        var found = new List<FunctionNode>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Stack<object>([root]);
        while (queue.Count > 0)
        {
            object next = queue.Pop();
            if (next is string or Type or MemberInfo or Pointer || !seen.Add(next))
            {
                continue;
            }

            if (next is FunctionNode function)
            {
                found.Add(function);
            }

            if (next is Array array)
            {
                if (!array.GetType().GetElementType()!.IsPrimitive)
                {
                    foreach (object? item in array)
                    {
                        if (item is not null)
                        {
                            queue.Push(item);
                        }
                    }
                }

                continue;
            }

            for (Type? type = next.GetType(); type is not null; type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsPrimitive && !field.FieldType.IsPointer && field.GetValue(next) is { } value)
                    {
                        queue.Push(value);
                    }
                }
            }
        }

        return found;
    }
}
