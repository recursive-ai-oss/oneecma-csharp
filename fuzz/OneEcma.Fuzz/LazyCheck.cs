using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// The engine's parse leaves function bodies out and parses each again at its first call. For valid input, the tree it gets that way
/// (every body deferred, then parsed again) must be the tree of a plain parse: the same nodes, positions, flags and declarations.
/// </summary>
internal static class LazyCheck
{
    /// <summary>Returns how many bodies were parsed again, or throws on the first difference.</summary>
    internal static int Check(string input, ParseOptions options)
    {
        var source = new SourceText(input, options.FileName);
        ParseResult full = JsParser.Parse(source, options);
        var deferring = new ParseOptions { Goal = options.Goal, Strict = options.Strict, MaxDepth = options.MaxDepth, LazyBodies = true, LazyBodyMinLength = 0, LazySourceMinLength = 0 };
        // The parser itself, without the plain parse that <see cref="JsParser"/> falls back to when there is anything to report:
        // dropping bodies and reusing their nodes must not change a single diagnostic.
        ParseResult lazy = new Parser(source, deferring, CancellationToken.None).Run();
        string expected = DiagnosticRenderer.RenderAll(full.Diagnostics);
        string actual = DiagnosticRenderer.RenderAll(lazy.Diagnostics);
        if (expected != actual)
        {
            throw new InvalidOperationException("diagnostics differ:\n" + expected + "--- deferred:\n" + actual);
        }

        if (full.HasErrors)
        {
            return 0;
        }

        int reparsed = 0;
        var pending = new Stack<(Node Full, Node Lazy)>();
        pending.Push((full.Program, lazy.Program));
        var a = new List<Node?>();
        var b = new List<Node?>();
        while (pending.TryPop(out (Node Full, Node Lazy) pair))
        {
            Node x = pair.Full;
            Node y = pair.Lazy;
            if (y is FunctionNode { Lazy: not null } deferred)
            {
                y = Parser.Reparse(source, deferred) ?? throw new InvalidOperationException("reparse gave up");
                reparsed++;
            }

            if (x.GetType() != y.GetType() || x.Start != y.Start || x.End != y.End || !NodeShape.SameScalars(x, y))
            {
                throw new InvalidOperationException($"{x.Kind} at {x.Start} differs from {y.Kind} at {y.Start}");
            }

            // Parentheses are around the node the first parse kept, not part of the text parsed again.
            if ((x is Expression e && e.IsParenthesized != ((Expression)pair.Lazy).IsParenthesized)
                || (x is FunctionDeclaration d && d.IsAnnexBHoisted != ((FunctionDeclaration)y).IsAnnexBHoisted))
            {
                throw new InvalidOperationException($"a flag of {x.Kind} at {x.Start} differs");
            }

            if (x is FunctionNode f)
            {
                CompareScopes(f.Scope, ((FunctionNode)y).Scope);
            }

            a.Clear();
            b.Clear();
            NodeShape.Children(x, a);
            NodeShape.Children(y, b);
            if (a.Count != b.Count)
            {
                throw new InvalidOperationException($"{x.Kind} at {x.Start} has {a.Count} children, {b.Count} after deferring");
            }

            for (int i = 0; i < a.Count; i++)
            {
                if ((a[i] is null) != (b[i] is null))
                {
                    throw new InvalidOperationException($"a child of {x.Kind} at {x.Start} is missing");
                }

                if (a[i] is not null)
                {
                    pending.Push((a[i]!, b[i]!));
                }
            }
        }

        return reparsed;
    }

    // A function inside is compared when its node is reached, so its scope is not followed from here.
    private static void CompareScopes(Scope x, Scope y)
    {
        if (x.Kind != y.Kind || x.Start != y.Start || x.IsArrowFunction != y.IsArrowFunction || x.SimpleCatchParameter != y.SimpleCatchParameter
            || !x.PrivateNames.Order().SequenceEqual(y.PrivateNames.Order()) || x.IsStrict != y.IsStrict || x.ContainsDirectEval != y.ContainsDirectEval || x.ContainsWith != y.ContainsWith
            || x.HasParameterExpressions != y.HasParameterExpressions || x.Bindings.Count != y.Bindings.Count || x.Children.Count != y.Children.Count)
        {
            throw new InvalidOperationException($"scope at {x.Start} differs: {x.Kind} {x.Bindings.Count}/{x.Children.Count} and {y.Bindings.Count}/{y.Children.Count}");
        }

        for (int i = 0; i < x.Bindings.Count; i++)
        {
            if (x.Bindings[i].Name != y.Bindings[i].Name || x.Bindings[i].Kind != y.Bindings[i].Kind
                || x.Bindings[i].Span != y.Bindings[i].Span || x.Bindings[i].AlsoVar != y.Bindings[i].AlsoVar
                || x.Bindings[i].FunctionDeclaration?.Start != y.Bindings[i].FunctionDeclaration?.Start || y.Bindings[i].Scope != y)
            {
                throw new InvalidOperationException($"binding {x.Bindings[i].Name} at {x.Start} differs");
            }
        }

        for (int i = 0; i < x.Children.Count; i++)
        {
            if (x.Children[i].Kind != ScopeKind.Function)
            {
                CompareScopes(x.Children[i], y.Children[i]);
            }
        }
    }

    /// <summary>Checks every .js file under the given directories, as script and module, sloppy and strict.</summary>
    internal static int RunFiles(IEnumerable<string> directories)
    {
        int files = 0;
        int findings = 0;
        long reparsed = 0;
        foreach (string directory in directories)
        {
            foreach (string path in Directory.EnumerateFiles(directory, "*.js", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(path);
                files++;
                for (int mode = 0; mode < 3; mode++)
                {
                    try
                    {
                        reparsed += Check(text, new ParseOptions { Goal = mode == 1 ? ParseGoal.Module : ParseGoal.Script, Strict = mode == 2 });
                    }
                    catch (Exception e)
                    {
                        if (++findings <= 20)
                        {
                            Console.WriteLine($"{path} (mode {mode}): {e.Message}");
                        }
                    }
                }
            }
        }

        Console.WriteLine($"lazy check: files={files} bodies parsed again={reparsed} findings={findings}");
        return findings == 0 ? 0 : 1;
    }
}
