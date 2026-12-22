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

        var saved = _lx.Save();
        int diagnostics = _diags.Count;
        if (open.Start != _t.Start)
        {
            Look();
        }

        int paren = open.IsPunct("<") ? SkipTypeParameters() : open.Start;
        if (paren >= 0 && !_arrowHeads.ContainsKey(paren))
        {
            MatchParentheses(paren);
        }

        bool answer = paren >= 0 && _arrowHeads[paren];
        _arrowHeads[open.Start] = answer;
        _lx.Restore(saved);
        if (_diags.Count > diagnostics)
        {
            _diags.RemoveRange(diagnostics, _diags.Count - diagnostics);
        }

        return answer;
    }

    // reading ahead counts against the same allowance as reading
    private Token Look()
    {
        if (--_tokensLeft < 0)
        {
            throw new InsufficientExecutionStackException();
        }

        return _lx.Scan();
    }

    // from just past '<' to just past the '(' after its '>'; where that '(' is, or -1
    private int SkipTypeParameters()
    {
        for (int depth = 1; depth > 0;)
        {
            var t = Look();
            if (t.Kind == TokenKind.EOF)
            {
                return -1;
            }

            depth += t.IsPunct("<") ? 1 : t.IsPunct("<<") ? 2 : t.IsPunct(">") ? -1 : 0;
        }

        var paren = Look();
        return paren.IsPunct("(") ? paren.Start : -1;
    }

    // from just past a '(', recording the answer for it and for every '(' inside it, so no text is matched twice
    private void MatchParentheses(int start)
    {
        var open = new Stack<int>([start]);
        var braces = new Stack<bool>(); // true for a template substitution
        var previous = default(Token);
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
