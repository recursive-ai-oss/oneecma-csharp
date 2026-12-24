using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>
/// Recursive-descent TypeScript parser producing the typed AST in Ast.cs. Never throws on bad input: problems become
/// <see cref="TypeScriptDiagnostic"/>s with line:column, and the parser resynchronises so later errors are reported too.
/// Out-of-scope constructs (conditional types with infer, mapped-type key remapping, template-literal types) get a TS9xxx
/// diagnostic naming the construct; they are never silently misparsed.
/// </summary>
[Experimental("OETS_SYNTAX")]
public sealed partial class Parser
{
    private readonly SourceFile _file;
    private readonly List<TypeScriptDiagnostic> _diags = [];
    private readonly HashSet<string> _refs = [];
    // out-of-scope diagnostics raised while speculating: kept if the speculation commits, dropped if it rolls back
    // syntax the host is asked about once parsing is done; those met while trying a reading wait in the pending list
    private readonly List<FeatureUse> _features = [];
    private readonly List<FeatureUse> _pendingUnsupported = [];

    private readonly record struct FeatureUse(LanguageFeature Feature, string Construct, SourceSpan Span);
    private readonly Lexer _lx;
    private Token _t;
    private int _prevEnd;
    private bool _prevWasName;
    private int _lastErrorPos = -1;
    private int _suppress;
    private bool _noIn;
    private bool _inGenerator;
    private bool _awaitKw = true; // `await` is a keyword at top level (REPL cells) and in async functions, an identifier in plain functions
    private int _depth;
    // chains such as `a + b + c` or `a.b.c` are read in loops, but each link is a level of the tree a walk recurses down
    private int _chain;
    private int _tallest; // the tallest the tree has been, counting both
    // how far statements, expressions and types may nest, counted together: the engine's own limit
    private static readonly int MaxNesting = new OneEcma.Syntax.ParseOptions().MaxDepth;
    private int _limit = MaxNesting;

    // thrown past every speculation, to start again where there is stack for the rest
    private sealed class LargeStackNeededException : Exception
    {
    }

    private void Descend()
    {
        DeepSource.Check();
        if (++_depth > _limit)
        {
            _depth--;
            if (_limit < MaxNesting)
            {
                throw new LargeStackNeededException();
            }

            // ends the parse, as running out of stack does: as a mere error it would make every enclosing arrow or type
            // argument attempt fail and read the same text again, doubling the work at each level
            throw new InsufficientExecutionStackException();
        }

        _tallest = Math.Max(_tallest, _depth + _chain);
    }

    private void Link() => _tallest = Math.Max(_tallest, _depth + ++_chain);

    /// <summary>Tokens read, counting those read again, so that tests can tell the work grows with the source.</summary>
    internal long TokensRead { get; private set; }
    // how many more tokens may be read; only text that is read over and over again runs out
    private long _tokensLeft;

    private Parser(SourceFile file)
    {
        _file = file;
        _lx = new Lexer(file.Text, _diags);
        _t = _lx.Scan();
        _tokensLeft = 100_000 + (64L * file.Text.Length);
    }

    /// <summary>Parses a whole .ts file (module or script). Errors are in <see cref="SourceFileNode.Diagnostics"/>; <paramref name="extension"/> may reject syntax.</summary>
    public static SourceFileNode Parse(string path, string text, TypeScriptExtension? extension = null)
    {
        try
        {
            return ParseSource(path, text, extension);
        }
        catch (Exception e) when (TypeScriptFaults.Is(e) || e is KeyNotFoundException)
        {
            throw TypeScriptFaults.Wrap(e);
        }
    }

    private static SourceFileNode ParseSource(string path, string text, TypeScriptExtension? extension)
    {
        // the extension is host code, so it is read and asked on this thread only, never on the large one: the caller may hold
        // a lock that it takes
        extension ??= TypeScriptExtension.None;
        IReadOnlyCollection<string> links = extension.LinkMarkers, transients = extension.TransientMarkers;

        // shallow source is read here; parsing changes nothing outside itself, so for the rest it can simply start again
        Read? read = null;
        if (DeepSource.CanSwitch)
        {
            try
            {
                read = ParseHere(path, text, DeepSource.ShallowNesting);
            }
            catch (LargeStackNeededException)
            {
            }
        }

        read ??= DeepSource.CanSwitch ? DeepSource.Run(() => ParseHere(path, text, MaxNesting)) : ParseHere(path, text, MaxNesting);
        var (p, file, stmts) = read;
        foreach (var use in p._features)
        {
            if (extension.RejectFeature(use.Feature, use.Construct, use.Span) is { } rejection)
            {
                p._diags.Add(new TypeScriptDiagnostic(rejection.Code, rejection.Message, use.Span));
            }
        }

        // these walk the tree
        bool tall = p._tallest > DeepSource.ShallowNesting;
        if (tall && DeepSource.CanSwitch)
        {
            return DeepSource.Run(() => Finish(p, path, text, file, stmts, tall, links, transients));
        }

        return Finish(p, path, text, file, stmts, tall, links, transients);
    }

    private sealed record Read(Parser Parser, SourceFile File, List<Statement> Statements);

    private static Read ParseHere(string path, string text, int limit)
    {
        var file = new SourceFile(path, text);
        var p = new Parser(file) { _ambient = SourceFileNode.IsDeclarationPath(path), _limit = limit };
        var stmts = new List<Statement>();
        try
        {
            while (p._t.Kind != TokenKind.EOF)
            {
                int before = p._t.Start;
                stmts.Add(p.ParseStatement());
                if (p._t.Start == before && p._t.Kind != TokenKind.EOF)
                {
                    p.Next();
                }
            }
        }
        catch (InsufficientExecutionStackException) when (limit == MaxNesting || p._tokensLeft < 0)
        {
            // nesting deeper than the stack allows, or too much backtracking: a diagnostic at the token being read, not a crashed host
            p._suppress = 0;
            p._lastErrorPos = -1; // said even where another error already is: the rest of the file was not read
            if (p._tokensLeft < 0)
            {
                p.Error("The code is too ambiguous to parse in reasonable time.", TypeScriptDiagnosticCodes.TooAmbiguousToParse);
            }
            else
            {
                p.Error("The code is nested too deeply to parse.", TypeScriptDiagnosticCodes.TooDeeplyNested);
            }
        }

        catch (InsufficientExecutionStackException)
        {
            throw new LargeStackNeededException();
        }

        return new Read(p, file, stmts);
    }

    private static SourceFileNode Finish(Parser p, string path, string text, SourceFile file, List<Statement> stmts, bool tall,
        IReadOnlyCollection<string> links, IReadOnlyCollection<string> transients)
    {
        // the built-in declarations are not a user's source
        if (p._diags.Count == 0 && path is not ("lib" or "lib.dom"))
        {
            try
            {
                p._diags.AddRange(GrammarChecks.Run(new SourceFileNode { File = file, Statements = stmts }, links, transients));
            }
            catch (InsufficientExecutionStackException)
            {
                // too deep for these checks: whatever walks the tree next reports it, at the statement concerned
            }
        }

        if (p._hasNamespaces && p._diags.Count == 0)
        {
            try
            {
                NamespaceResolution.Run(stmts);
            }
            catch (InsufficientExecutionStackException)
            {
                p.Error("The code is nested too deeply to parse.", TypeScriptDiagnosticCodes.TooDeeplyNested);
            }
        }

        return new SourceFileNode
        {
            Span = new SourceSpan(0, text.Length, 1, 1),
            File = file,
            Statements = stmts,
            Diagnostics = p._diags.OrderBy(d => d.Span.Start).ToList(),
            ValueReferences = p._refs,
            NeedsLargeStack = tall,
            TokensRead = p.TokensRead,
        };
    }

    // ---------- token plumbing ----------

    private void Next()
    {
        if (--_tokensLeft < 0)
        {
            throw new InsufficientExecutionStackException();
        }

        if ((++TokensRead & 255) == 0)
        {
            Types.CheckCancellation.Poll();
        }

        _prevEnd = _t.End;
        _prevWasName = _t.Kind == TokenKind.Identifier && !Reserved.Contains(_t.Text);
        _t = _lx.Scan();
    }

    private bool At(string s) => _t.Is(s);

    private bool AtPunct(string s) => _t.Kind == TokenKind.Punct && _t.Text == s;

    private bool Eat(string s)
    {
        if (_t.Is(s))
        {
            Next();
            return true;
        }

        return false;
    }

    private Token Peek()
    {
        var st = _lx.Save();
        int dc = _diags.Count;
        var t = _lx.Scan();
        _lx.Restore(st);
        if (_diags.Count > dc)
        {
            _diags.RemoveRange(dc, _diags.Count - dc);
        }

        return t;
    }

    private readonly record struct Mark(LexerState Lx, Token T, int PrevEnd, int Diags, int LastErr, int Suppress, bool NoIn, bool Gen, bool AwaitKw, bool SpecFailed, int Pending, bool Ambient, bool PrevWasName, int Chain, int Features);

    private Mark MarkState() => new(_lx.Save(), _t, _prevEnd, _diags.Count, _lastErrorPos, _suppress, _noIn, _inGenerator, _awaitKw, _specFailed, _pendingUnsupported.Count, _ambient, _prevWasName, _chain, _features.Count);

    private void Reset(Mark m)
    {
        _lx.Restore(m.Lx);
        _t = m.T;
        _prevEnd = m.PrevEnd;
        _prevWasName = m.PrevWasName;
        if (_diags.Count > m.Diags)
        {
            _diags.RemoveRange(m.Diags, _diags.Count - m.Diags);
        }

        _lastErrorPos = m.LastErr;
        _suppress = m.Suppress;
        _noIn = m.NoIn;
        _inGenerator = m.Gen;
        _awaitKw = m.AwaitKw;
        _ambient = m.Ambient;
        _specFailed = m.SpecFailed;
        _chain = m.Chain;
        if (_features.Count > m.Features)
        {
            _features.RemoveRange(m.Features, _features.Count - m.Features);
        }

        if (_pendingUnsupported.Count > m.Pending)
        {
            _pendingUnsupported.RemoveRange(m.Pending, _pendingUnsupported.Count - m.Pending);
        }
    }

    /// <summary>Runs <paramref name="f"/> speculatively; on null/errors the parser state is rolled back.</summary>
    private T? Try<T>(Func<T?> f) where T : class
    {
        var m = MarkState();
        int errs = _diags.Count;
        _suppress++;
        _specFailed = false;
        T? r;
        try
        {
            r = f();
        }
        finally
        {
            _suppress--;
        }

        // suppressed parser errors set _specFailed; lexer errors land in _diags directly
        if (r is null || _diags.Count > errs || _specFailed)
        {
            Reset(m);
            return null;
        }

        _specFailed = m.SpecFailed;
        if (_suppress == 0 && _pendingUnsupported.Count > 0)
        {
            _features.AddRange(_pendingUnsupported);
            _pendingUnsupported.Clear();
        }

        return r;
    }

    private bool _specFailed;

    private T Fin<T>(T node, Token start) where T : Node
    {
        node.Span = new SourceSpan(start.Start, Math.Max(_prevEnd, start.Start), start.Line, start.Column);
        return node;
    }

    private T FinAt<T>(T node, SourceSpan start) where T : Node
    {
        node.Span = new SourceSpan(start.Start, Math.Max(_prevEnd, start.Start), start.Line, start.Column);
        return node;
    }

    // ---------- diagnostics ----------

    private void Error(string msg, string code = "TS1005") => ErrorAt(_t.Span, msg, code);

    private void ErrorAt(SourceSpan span, string msg, string code = "TS1005")
    {
        if (_suppress > 0)
        {
            _specFailed = true;
            return;
        }

        if (span.Start == _lastErrorPos)
        {
            return; // one error per position avoids cascades
        }

        _lastErrorPos = span.Start;
        _diags.Add(new TypeScriptDiagnostic(code, msg, span));
    }

    /// <summary>A construct the front-end supports: an error only if the host rejects it.</summary>
    private void Supported(LanguageFeature feature, string construct, SourceSpan span) =>
        (_suppress > 0 ? _pendingUnsupported : _features).Add(new FeatureUse(feature, construct, span));

    private void Expect(string s)
    {
        if (_t.Is(s))
        {
            Next();
            return;
        }

        Error($"'{s}' expected.");
    }

    private void ConsumeSemicolon()
    {
        if (AtPunct(";"))
        {
            Next();
            return;
        }

        if (AtPunct("}") || _t.Kind == TokenKind.EOF || _t.NewlineBefore)
        {
            return;
        }

        Error("';' expected.");
        // resync: skip the rest of the line so one slip does not become a string of errors
        while (_t.Kind != TokenKind.EOF && !_t.NewlineBefore && !AtPunct("}") && !AtPunct(";"))
        {
            Next();
        }

        if (AtPunct(";"))
        {
            Next();
        }
    }

    // ---------- identifiers ----------

    private static readonly HashSet<string> Reserved =
    [
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum", "export", "extends",
        "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null", "return", "super", "switch", "this",
        "throw", "true", "try", "typeof", "var", "void", "while", "with",
    ];

    private bool AtIdentifier => _t.Kind == TokenKind.Identifier && (_t.Escaped || !Reserved.Contains(_t.Text));

    private Identifier ParseIdentifier()
    {
        var st = _t;
        if (AtIdentifier)
        {
            string n = _t.Text;
            Next();
            return Fin(new Identifier { Name = n }, st);
        }

        Error(_t.Kind == TokenKind.Identifier ? $"'{_t.Text}' is a reserved word; identifier expected." : "Identifier expected.", "TS1003");
        return Fin(new Identifier { Name = "" }, st);
    }

    /// <summary>Any IdentifierName including reserved words (after '.', as property keys).</summary>
    private Identifier ParseIdentifierName()
    {
        var st = _t;
        if (_t.Kind == TokenKind.Identifier)
        {
            string n = _t.Text;
            Next();
            return Fin(new Identifier { Name = n }, st);
        }

        Error("Identifier expected.", "TS1003");
        return Fin(new Identifier { Name = "" }, st);
    }

    // ---------- JSDoc ----------

    private JsDocComment? DocOf(Token t)
    {
        if (t.DocStart < 0)
        {
            return null;
        }

        string raw = _file.Text.Substring(t.DocStart, t.DocEnd - t.DocStart);
        var (line, col) = (_file.PositionOf(t.DocStart));
        var span = new SourceSpan(t.DocStart, t.DocEnd, line, col);
        // strip delimiters and the leading '*' decoration
        string body = raw[3..^2];
        var lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var cleaned = new List<string>(lines.Length);
        foreach (string l in lines)
        {
            string x = l.TrimStart();
            if (x.StartsWith('*'))
            {
                x = x[1..];
                if (x.StartsWith(' '))
                {
                    x = x[1..];
                }
            }

            cleaned.Add(x.TrimEnd());
        }

        var summary = new StringBuilder();
        var tags = new List<JsDocTag>();
        string? tagName = null;
        var tagText = new StringBuilder();
        void Flush()
        {
            if (tagName is null)
            {
                return;
            }

            string text = tagText.ToString().Trim();
            string? typeText = null, paramName = null;
            if (text.StartsWith('{'))
            {
                int depth = 0, i = 0;
                for (; i < text.Length; i++)
                {
                    if (text[i] == '{')
                    {
                        depth++;
                    }
                    else if (text[i] == '}' && --depth == 0)
                    {
                        break;
                    }
                }

                if (i < text.Length)
                {
                    typeText = text[1..i].Trim();
                    text = text[(i + 1)..].TrimStart();
                }
            }

            if (tagName is "param" or "property" or "prop" or "template" or "typeParam")
            {
                int sp = text.IndexOfAny([' ', '\t', '\n']);
                string nm = sp < 0 ? text : text[..sp];
                if (nm.Length > 0)
                {
                    paramName = nm.TrimStart('[').TrimEnd(']');
                    text = sp < 0 ? "" : text[sp..].TrimStart(' ', '\t', '-').TrimStart();
                }
            }

            tags.Add(new JsDocTag(tagName, typeText, paramName, text, span));
            tagName = null;
            tagText.Clear();
        }

        foreach (string l in cleaned)
        {
            string tl = l.TrimStart();
            if (tl.StartsWith('@') && tl.Length > 1 && (char.IsLetter(tl[1])))
            {
                Flush();
                int e = 1;
                while (e < tl.Length && (char.IsLetterOrDigit(tl[e]) || tl[e] == '_' || tl[e] == '-'))
                {
                    e++;
                }

                tagName = tl[1..e];
                tagText.Append(tl[e..]);
            }
            else if (tagName is not null)
            {
                tagText.Append('\n').Append(l);
            }
            else
            {
                summary.Append(l).Append('\n');
            }
        }

        Flush();
        return new JsDocComment { Span = span, Summary = summary.ToString().Trim(), Tags = tags };
    }
}
