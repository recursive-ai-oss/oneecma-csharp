namespace RecursiveAI.OneEcma.TypeScript.Syntax;

public sealed partial class Parser
{
    // an arrow head is tried and, when it is not one, the same text is read again as an expression. Nested heads
    // that are all tried would double the work at each level, so those that cannot be arrows are ruled out first.
    private readonly Dictionary<int, bool> _arrowHeads = [];

    /// <summary>
    /// False when the '(' or '&lt;' cannot start an arrow function: its ')' is missing or is followed by neither
    /// '=&gt;' nor a return type. <paramref name="open"/> is the current token or the one after it.
    /// </summary>
    private bool MayBeArrowHead(Token open)
    {
        if (_arrowHeads.TryGetValue(open.Start, out bool known))
        {
            return known;
        }

        int paren = open.Start;
        if (open.IsPunct("<"))
        {
            paren = AfterTypeList(open) is { } next && next.IsPunct("(") ? next.Start : -1;
            if (paren >= 0 && !_arrowHeads.ContainsKey(paren))
            {
                ReadAhead(AfterTypeList(open)!.Value, MatchParentheses);
            }
        }
        else
        {
            ReadAhead(open, MatchParentheses);
        }

        bool answer = paren >= 0 && _arrowHeads[paren];
        _arrowHeads[open.Start] = answer;
        return answer;
    }

    // for each '<' already matched: the token after its '>', or null when it has none that the parser could reach
    private readonly Dictionary<int, Token?> _typeLists = [];

    /// <summary>
    /// The token after the '&gt;' that closes this '&lt;', or null when nothing closes it. Trying type arguments that
    /// are never closed, or are followed by the wrong token, would read the same text again from every '&lt;' in it.
    /// </summary>
    private Token? AfterTypeList(Token open)
    {
        if (!_typeLists.ContainsKey(open.Start))
        {
            ReadAhead(open, MatchAngles);
        }

        return _typeLists[open.Start];
    }

    // runs a match from just past a token, leaving the lexer and the diagnostics as they were
    private void ReadAhead(Token from, Action<int> match)
    {
        var saved = _lx.Save();
        int diagnostics = _diags.Count;
        _lx.Restore(new LexerState { Pos = from.End, Line = from.Line, LineStart = from.Start - from.Column + 1 });
        match(from.Start);
        _lx.Restore(saved);
        if (_diags.Count > diagnostics)
        {
            _diags.RemoveRange(diagnostics, _diags.Count - diagnostics);
        }
    }

    // reading ahead counts against the same allowance as reading
    private Token Look()
    {
        if (--_tokensLeft < 0)
        {
            throw new InsufficientExecutionStackException();
        }

        TokensRead++;
        return _lx.Scan();
    }

    // an open '<', bracket or template substitution ('$'), and how many type lists are nested inside it
    private record struct Nest(char Kind, int Start, int Inside, bool AfterName = false);

    // from just past a '<', recording the answer for it and for every '<' inside it, so no text is matched twice
    private void MatchAngles(int start)
    {
        var open = new List<Nest> { new('<', start, 0, start != _t.Start || _prevWasName) };
        int closed = -1; // a '<' whose '>' has just been read
        bool reachable = false;
        bool argumentsOfAName = false;
        var previous = new Token { Text = "" };
        for (; ; )
        {
            var t = Look();
            if (closed >= 0)
            {
                _typeLists[closed] = reachable ? t : null;
                closed = -1;

                // no type goes on with '(' after its arguments, so the lists around this one cannot be read either
                while (argumentsOfAName && t.IsPunct("(") && open.Count > 0 && open[^1].Kind == '<')
                {
                    Abandon(open);
                }
            }

            if (open.Count == 0)
            {
                return;
            }

            // no type holds a '/', and reading one as division could run past what it is part of
            if (t.Kind == TokenKind.EOF || t.IsPunct("/") || t.IsPunct("/="))
            {
                while (open.Count > 0)
                {
                    Abandon(open);
                }

                return;
            }

            if (t.IsPunct("<"))
            {
                // after a name these are its arguments; elsewhere they may be a function type's type parameters
                bool named = previous.Kind == TokenKind.Identifier && !Reserved.Contains(previous.Text) && previous.Text is not ("is" or "keyof");
                open.Add(new('<', t.Start, 0, named));
            }
            else if (t.IsPunct(">"))
            {
                if (open[^1].Kind == '<')
                {
                    closed = open[^1].Start;
                    argumentsOfAName = open[^1].AfterName;
                    int height = open[^1].Inside + 1;

                    // ParseType refuses to nest further than this, so a deeper list can never be read
                    reachable = height <= MaxNesting;
                    Pop(open, height);
                }
            }
            else if (t.IsPunct("(") || t.IsPunct("[") || t.IsPunct("{"))
            {
                open.Add(new(t.Text[0], t.Start, 0));
            }
            else if (t.Kind == TokenKind.Template && !t.IsTemplateTail)
            {
                open.Add(new('$', t.Start, 0));
            }
            else if (t.IsPunct(")") || t.IsPunct("]") || t.IsPunct("}") || t.IsPunct(";"))
            {
                while (open.Count > 0 && open[^1].Kind == '<')
                {
                    Abandon(open);
                }

                if (open.Count > 0 && !t.IsPunct(";"))
                {
                    bool substitution = open[^1].Kind == '$' && t.IsPunct("}");
                    int inside = open[^1].Inside;
                    if (substitution && !_lx.ScanTemplateContinuation(t).IsTemplateTail)
                    {
                        continue;
                    }

                    Pop(open, inside);
                }
            }

            previous = t;
        }
    }

    private void Abandon(List<Nest> open)
    {
        if (open[^1].Kind == '<')
        {
            _typeLists[open[^1].Start] = null;
        }

        open.RemoveAt(open.Count - 1);
    }

    private static void Pop(List<Nest> open, int height)
    {
        open.RemoveAt(open.Count - 1);
        if (open.Count > 0 && height > open[^1].Inside)
        {
            open[^1] = open[^1] with { Inside = height };
        }
    }

    // from just past a '(', recording the answer for it and for every '(' inside it, so no text is matched twice
    private void MatchParentheses(int start)
    {
        var open = new Stack<int>([start]);
        var braces = new Stack<bool>(); // true for a template substitution
        var previous = new Token { Text = "" };
        var t = Look();
        while (open.Count > 0)
        {
            if (t.Kind == TokenKind.EOF)
            {
                Settle(open, false);
                return;
            }

            // whether a '/' here divides or starts a regular expression is the parser's to say; when in doubt, try
            if ((t.IsPunct("/") || t.IsPunct("/=")) && !EndsOperand(previous))
            {
                Settle(open, true);
                return;
            }

            if (t.IsPunct("}") && braces.TryPop(out bool substitution) && substitution)
            {
                t = _lx.ScanTemplateContinuation(t);
            }

            if (t.IsPunct("{"))
            {
                braces.Push(false);
            }
            else if (t.Kind == TokenKind.Template && !t.IsTemplateTail)
            {
                braces.Push(true);
            }

            previous = t;
            t = Look();
            if (previous.IsPunct("("))
            {
                open.Push(previous.Start);
            }
            else if (previous.IsPunct(")"))
            {
                _arrowHeads[open.Pop()] = t.IsPunct("=>") || t.IsPunct(":");
            }
        }
    }

    private void Settle(Stack<int> open, bool answer)
    {
        foreach (int position in open)
        {
            _arrowHeads[position] = answer;
        }
    }

    private static bool EndsOperand(Token t) => t.Kind switch
    {
        TokenKind.Number or TokenKind.BigInt or TokenKind.String => true,
        TokenKind.Identifier => !Reserved.Contains(t.Text) && t.Text is not ("await" or "yield" or "of"),
        TokenKind.Template => t.IsTemplateTail,
        TokenKind.Punct => t.Text == "]",
        _ => false,
    };
}
