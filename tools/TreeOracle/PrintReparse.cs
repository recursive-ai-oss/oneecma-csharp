using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

/// <summary>
/// The reference the tree analyzer is checked against: it writes a built tree as ECMAScript text, parses that text with the real parser, and reads the
/// parser's scopes, flags and diagnostics back onto the built tree's spans. The engine does not ship this route; the unit tests and the test262 runner
/// compare it with <see cref="TreeBinder"/> to prove that scope analysis and the early errors over a tree agree with the parser's.
/// </summary>
internal static class PrintReparse
{
    private const int MaxChars = 1 << 27;
    private const int MaxDiagnostics = 100;

    /// <summary>Validates and analyzes a built tree by writing it as text and parsing the text.</summary>
    internal static ParseResult Bind(Program tree, SourceText source, ParseGoal goal, CancellationToken ct)
    {
        var diags = new List<Diagnostic>();
        if (!TreeBinder.Preflight(tree, source, goal, diags, ct))
        {
            return new ParseResult(tree, source, diags);
        }

        var printer = new TreePrinter(MaxChars);
        printer.Print(tree);
        if (printer.TooLarge)
        {
            diags.Add(TreeBinder.Make(source, tree, "tree-too-large", "Invalid syntax tree: the tree is too large to check (more than " + MaxChars + " characters when written as source)"));
            return new ParseResult(tree, source, diags);
        }

        ct.ThrowIfCancellationRequested();
        var generated = new SourceText(printer.Text.ToString(), source.Name);
        ParseResult parsed = JsParser.Parse(generated, new ParseOptions { Goal = goal, FileName = source.Name }, ct);
        if (parsed.HasErrors)
        {
            foreach (Diagnostic d in parsed.Diagnostics)
            {
                if (d.Severity == Severity.Error)
                {
                    diags.Add(MapDiagnostic(d, printer, source));
                    if (diags.Count >= MaxDiagnostics)
                    {
                        break;
                    }
                }
            }

            return new ParseResult(tree, source, diags);
        }

        if (!Transfer(tree, parsed, printer, source, diags, ct))
        {
            return new ParseResult(tree, source, diags);
        }

        return new ParseResult(parsed.Program, source, Array.Empty<Diagnostic>(), parsed.AsyncBody);
    }

    private static Span Map(Span g, TreePrinter printer, SourceText source)
    {
        int i = Locate(printer, g.Start, g.End);
        if (i < 0)
        {
            return new Span(0, 0);
        }

        Node n = printer.Nodes[i];
        int len = source.Text.Length;
        int start = Math.Clamp(n.Start, 0, len);
        return new Span(start, Math.Clamp(n.End, start, len));
    }

    /// <summary>The innermost written node whose text contains the generated range, or -1.</summary>
    private static int Locate(TreePrinter printer, int start, int end)
    {
        List<int> starts = printer.Starts;
        int lo = 0;
        int hi = starts.Count - 1;
        int found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (starts[mid] <= start)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        while (found >= 0 && printer.Ends[found] < end)
        {
            found = printer.Parents[found];
        }

        return found;
    }

    private static Diagnostic MapDiagnostic(Diagnostic d, TreePrinter printer, SourceText source)
    {
        var mapped = new Diagnostic(d.Kind, d.Code, d.Headline, source, Map(d.PrimarySpan, printer, source), d.Severity) { PrimaryLabel = d.PrimaryLabel };
        foreach (Label l in d.SecondaryLabels)
        {
            mapped.SecondaryLabels.Add(l with { Span = Map(l.Span, printer, source) });
        }

        mapped.Notes.AddRange(d.Notes);
        mapped.Help.AddRange(d.Help);
        return mapped;
    }

    /// <summary>
    /// Walks the built and parsed trees together. They must have the same shape and the same literals and flags; then each parsed node takes the
    /// built node's span, parenthesization and host data, and every scope binding takes the span of the node that declared it.
    /// </summary>
    private static bool Transfer(Program built, ParseResult parsed, TreePrinter printer, SourceText source, List<Diagnostic> diags, CancellationToken ct)
    {
        var pairs = new Stack<(Node B, Node P)>();
        var done = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        var bk = new List<Node?>();
        var pk = new List<Node?>();
        pairs.Push((built, parsed.Program));
        int count = 0;
        while (pairs.Count > 0)
        {
            (Node b, Node p) = pairs.Pop();
            if ((++count & 0x3FF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (b.Kind != p.Kind || !NodeShape.SameScalars(b, p))
            {
                return Mismatch(b, source, diags);
            }

            bk.Clear();
            pk.Clear();
            NodeShape.Children(b, bk);
            NodeShape.Children(p, pk);
            if (bk.Count != pk.Count)
            {
                return Mismatch(b, source, diags);
            }

            for (int i = bk.Count - 1; i >= 0; i--)
            {
                if ((bk[i] is null) != (pk[i] is null))
                {
                    return Mismatch(b, source, diags);
                }

                if (bk[i] is { } bc)
                {
                    pairs.Push((bc, pk[i]!));
                }
            }

            if (!done.Add(p))
            {
                continue;
            }

            p.Start = b.Start;
            p.End = b.End;
            if (p is Expression pe && b is Expression be)
            {
                pe.IsParenthesized = be.IsParenthesized;
            }

            switch (p)
            {
                case FunctionNode pf:
                    pf.HostData = ((FunctionNode)b).HostData;
                    break;
                case ClassNode pc:
                    pc.HostData = ((ClassNode)b).HostData;
                    break;
                case PropertyDefinition pd:
                    pd.HostData = ((PropertyDefinition)b).HostData;
                    break;
            }
        }

        if (parsed.AsyncBody is { } body)
        {
            body.Start = built.Start;
            body.End = built.End;
            body.Body.Start = built.Start;
            body.Body.End = built.End;
        }

        RemapScopes(parsed.Program.Scope, printer, source);
        return true;
    }

    private static bool Mismatch(Node built, SourceText source, List<Diagnostic> diags)
    {
        diags.Add(TreeBinder.Make(source, built, "tree-shape", "Invalid syntax tree: this " + built.Kind + " is not what a parser would produce for this tree here (check where it is used, its operator, names and literal values, and that statements that cannot stand alone are inside a block)"));
        return false;
    }

    private static void RemapScopes(Scope top, TreePrinter printer, SourceText source)
    {
        var stack = new Stack<Scope>();
        var seen = new HashSet<Scope>(ReferenceEqualityComparer.Instance);
        stack.Push(top);
        while (stack.Count > 0)
        {
            Scope s = stack.Pop();
            if (!seen.Add(s))
            {
                continue;
            }

            s.Start = Map(new Span(s.Start, s.Start), printer, source).Start;
            foreach (Binding b in s.Bindings.Iter())
            {
                b.Span = Map(b.Span, printer, source);
            }

            foreach (Scope c in s.Children)
            {
                stack.Push(c);
            }
        }
    }
}
