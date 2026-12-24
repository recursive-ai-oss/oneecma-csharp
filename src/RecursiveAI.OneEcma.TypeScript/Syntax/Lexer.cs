using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.TypeScript.Syntax;

internal enum TokenKind
{
    EOF,
    Identifier,   // includes keywords; the parser decides by Text (contextual keywords are common in TS)
    PrivateName,  // #x, Text excludes '#'
    Number,
    BigInt,
    String,       // Text is the cooked value
    Template,     // one template chunk: NoSubstitutionTemplate / Head / Middle / Tail (see IsTemplateTail)
    Regex,
    Punct,
    Invalid,
}

internal struct Token
{
    public TokenKind Kind;
    public int Start;
    public int End;
    public int Line;
    public int Column;
    public bool NewlineBefore;
    public bool Escaped;       // identifier written with \u escapes
    public bool IsTemplateTail; // chunk ended with a backtick (not "${")
    public string Text;        // identifier name / punctuator / cooked string / cooked template (null if invalid escape)
    public string? Raw;        // template raw text
    public int DocStart;       // JSDoc comment immediately before this token, or -1
    public int DocEnd;

    public readonly bool Is(string punctOrWord) =>
        (Kind == TokenKind.Punct || (Kind == TokenKind.Identifier && !Escaped)) && Text == punctOrWord;

    public readonly bool IsPunct(string p) => Kind == TokenKind.Punct && Text == p;

    public readonly SourceSpan Span => new(Start, End, Line, Column);
}

internal struct LexerState
{
    public int Pos;
    public int Line;
    public int LineStart;
}

/// <summary>On-demand scanner. The parser drives re-scans for regex, template continuation and '&gt;' splitting.</summary>
internal sealed class Lexer
{
    private readonly string _s;
    private readonly List<TypeScriptDiagnostic> _diags;
    private int _pos;
    private int _line = 1;
    private int _lineStart;

    public Lexer(string text, List<TypeScriptDiagnostic> diagnostics)
    {
        _s = text;
        _diags = diagnostics;
        if (text.StartsWith("#!", StringComparison.Ordinal))
        {
            while (_pos < text.Length && !IsLineBreak(text[_pos]))
            {
                _pos++;
            }
        }
    }

    public LexerState Save() => new() { Pos = _pos, Line = _line, LineStart = _lineStart };

    public void Restore(LexerState s)
    {
        _pos = s.Pos;
        _line = s.Line;
        _lineStart = s.LineStart;
    }

    // lone surrogates are legal in JS strings ("\uD83D"), so avoid ConvertFromUtf32's validation
    private static void AppendCodePoint(StringBuilder sb, int cp)
    {
        if (cp is >= 0xD800 and <= 0xDFFF)
        {
            sb.Append((char)cp);
        }
        else
        {
            sb.Append(char.ConvertFromUtf32(cp));
        }
    }

    private static bool IsLineBreak(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    private static bool IsIdStart(char c) => c is '$' or '_' || char.IsLetter(c) || char.IsSurrogate(c) || (c > 127 && char.GetUnicodeCategory(c) == UnicodeCategory.LetterNumber);

    internal static bool IsIdPart(char c) => IsIdStart(c) || char.IsDigit(c) || c == '\u200c' || c == '\u200d' ||
        (c > 127 && char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DecimalDigitNumber);

    private void Error(string code, string msg, int start, int line, int col) =>
        _diags.Add(new TypeScriptDiagnostic(code, msg, new SourceSpan(start, Math.Max(start, _pos), line, col)));

    private void NewLine(char c)
    {
        if (c == '\r' && _pos < _s.Length && _s[_pos] == '\n')
        {
            _pos++;
        }

        _line++;
        _lineStart = _pos;
    }

    public Token Scan()
    {
        bool nl = false;
        int docStart = -1, docEnd = -1;
        // trivia
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (c is ' ' or '\t' or '\v' or '\f' or '\u00a0' or '\ufeff' || (c > 127 && char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator))
            {
                _pos++;
            }
            else if (IsLineBreak(c))
            {
                _pos++;
                NewLine(c);
                nl = true;
            }
            else if (c == '/' && _pos + 1 < _s.Length && _s[_pos + 1] == '/')
            {
                _pos += 2;
                while (_pos < _s.Length && !IsLineBreak(_s[_pos]))
                {
                    _pos++;
                }
            }
            else if (c == '/' && _pos + 1 < _s.Length && _s[_pos + 1] == '*')
            {
                int cs = _pos, cl = _line, cc = _pos - _lineStart + 1;
                bool isDoc = _pos + 2 < _s.Length && _s[_pos + 2] == '*' && !(_pos + 3 < _s.Length && _s[_pos + 3] == '/');
                _pos += 2;
                bool closed = false;
                while (_pos < _s.Length)
                {
                    char d = _s[_pos];
                    if (d == '*' && _pos + 1 < _s.Length && _s[_pos + 1] == '/')
                    {
                        _pos += 2;
                        closed = true;
                        break;
                    }

                    _pos++;
                    if (IsLineBreak(d))
                    {
                        NewLine(d);
                        nl = true;
                    }
                }

                if (!closed)
                {
                    Error("TS1010", "Unterminated comment.", cs, cl, cc);
                }
                else if (isDoc)
                {
                    docStart = cs;
                    docEnd = _pos;
                }
            }
            else
            {
                break;
            }
        }

        var t = new Token { Start = _pos, Line = _line, Column = _pos - _lineStart + 1, NewlineBefore = nl, DocStart = docStart, DocEnd = docEnd, Text = "" };
        if (_pos >= _s.Length)
        {
            t.Kind = TokenKind.EOF;
            t.End = _pos;
            return t;
        }

        char ch = _s[_pos];
        if (IsIdStart(ch) || ch == '\\')
        {
            ScanIdentifier(ref t);
        }
        else if (ch == '#' && _pos + 1 < _s.Length && (IsIdStart(_s[_pos + 1]) || _s[_pos + 1] == '\\'))
        {
            _pos++;
            ScanIdentifier(ref t);
            t.Kind = TokenKind.PrivateName;
        }
        else if (char.IsAsciiDigit(ch) || (ch == '.' && _pos + 1 < _s.Length && char.IsAsciiDigit(_s[_pos + 1])))
        {
            ScanNumber(ref t);
        }
        else if (ch is '"' or '\'')
        {
            ScanString(ref t, ch);
        }
        else if (ch == '`')
        {
            _pos++;
            ScanTemplateChunk(ref t);
        }
        else
        {
            ScanPunct(ref t);
        }

        t.End = _pos;
        return t;
    }

    private void ScanIdentifier(ref Token t)
    {
        int start = _pos;
        StringBuilder? sb = null;
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (c == '\\' && _pos + 1 < _s.Length && _s[_pos + 1] == 'u')
            {
                sb ??= new StringBuilder(_s, start, _pos - start, 32);
                int cp = ReadUnicodeEscape();
                if (cp < 0)
                {
                    break;
                }

                AppendCodePoint(sb, cp);
                t.Escaped = true;
            }
            else if (IsIdPart(c))
            {
                sb?.Append(c);
                _pos++;
            }
            else
            {
                break;
            }
        }

        if (_pos == start)
        {
            Error("TS1127", "Invalid character.", start, t.Line, t.Column);
            _pos++;
            t.Kind = TokenKind.Invalid;
            t.Text = _s.Substring(start, 1);
            return;
        }

        t.Kind = TokenKind.Identifier;
        t.Text = sb?.ToString() ?? _s.Substring(start, _pos - start);
    }

    // at '\\' 'u'; returns code point or -1 (and reports)
    private int ReadUnicodeEscape()
    {
        int save = _pos;
        _pos += 2;
        int cp = 0;
        if (_pos < _s.Length && _s[_pos] == '{')
        {
            _pos++;
            int digits = 0;
            while (_pos < _s.Length && char.IsAsciiHexDigit(_s[_pos]))
            {
                cp = (cp * 16) + Convert.ToInt32(_s[_pos].ToString(), 16);
                _pos++;
                digits++;
                if (cp > 0x10FFFF)
                {
                    break;
                }
            }

            if (digits == 0 || cp > 0x10FFFF || _pos >= _s.Length || _s[_pos] != '}')
            {
                _pos = save + 2;
                Error("TS1125", "Invalid Unicode escape sequence.", save, _line, save - _lineStart + 1);
                return -1;
            }

            _pos++;
            return cp;
        }

        for (int i = 0; i < 4; i++)
        {
            if (_pos >= _s.Length || !char.IsAsciiHexDigit(_s[_pos]))
            {
                _pos = save + 2;
                Error("TS1125", "Invalid Unicode escape sequence.", save, _line, save - _lineStart + 1);
                return -1;
            }

            cp = (cp * 16) + Convert.ToInt32(_s[_pos].ToString(), 16);
            _pos++;
        }

        return cp;
    }

    private void ScanNumber(ref Token t)
    {
        int start = _pos;
        t.Kind = TokenKind.Number;
        char c = _s[_pos];
        if (c == '0' && _pos + 1 < _s.Length && "xXoObB".Contains(_s[_pos + 1]))
        {
            char k = char.ToLowerInvariant(_s[_pos + 1]);
            _pos += 2;
            int ds = _pos;
            while (_pos < _s.Length && (char.IsAsciiHexDigit(_s[_pos]) || _s[_pos] == '_'))
            {
                _pos++;
            }

            if (_pos == ds)
            {
                Error("TS1124", "Digit expected.", start, t.Line, t.Column);
            }

            _ = k;
        }
        else
        {
            while (_pos < _s.Length && (char.IsAsciiDigit(_s[_pos]) || _s[_pos] == '_'))
            {
                _pos++;
            }

            if (_pos < _s.Length && _s[_pos] == '.')
            {
                _pos++;
                while (_pos < _s.Length && (char.IsAsciiDigit(_s[_pos]) || _s[_pos] == '_'))
                {
                    _pos++;
                }
            }

            if (_pos < _s.Length && (_s[_pos] is 'e' or 'E'))
            {
                int save = _pos;
                _pos++;
                if (_pos < _s.Length && _s[_pos] is '+' or '-')
                {
                    _pos++;
                }

                if (_pos < _s.Length && char.IsAsciiDigit(_s[_pos]))
                {
                    while (_pos < _s.Length && (char.IsAsciiDigit(_s[_pos]) || _s[_pos] == '_'))
                    {
                        _pos++;
                    }
                }
                else
                {
                    _pos = save;
                }
            }
        }

        if (_pos < _s.Length && _s[_pos] == 'n')
        {
            _pos++;
            t.Kind = TokenKind.BigInt;
        }

        if (_pos < _s.Length && IsIdStart(_s[_pos]))
        {
            Error("TS1351", "An identifier or keyword cannot immediately follow a numeric literal.", _pos, _line, _pos - _lineStart + 1);
        }

        t.Text = _s.Substring(start, _pos - start);
    }

    private void ScanString(ref Token t, char quote)
    {
        int start = _pos;
        _pos++;
        var sb = new StringBuilder();
        bool closed = false;
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (c == quote)
            {
                _pos++;
                closed = true;
                break;
            }

            if (c == '\\')
            {
                _pos++;
                ReadEscape(sb, inTemplate: false, out _);
                continue;
            }

            if (c is '\n' or '\r')
            {
                break;
            }

            sb.Append(c);
            _pos++;
        }

        if (!closed)
        {
            Error("TS1002", "Unterminated string literal.", start, t.Line, t.Column);
        }

        t.Kind = TokenKind.String;
        t.Text = sb.ToString();
    }

    // after the backslash. Returns false in `valid` for bad escapes (templates tolerate them in tagged use).
    private void ReadEscape(StringBuilder sb, bool inTemplate, out bool valid)
    {
        valid = true;
        if (_pos >= _s.Length)
        {
            return;
        }

        char c = _s[_pos++];
        switch (c)
        {
            case 'n': sb.Append('\n'); break;
            case 't': sb.Append('\t'); break;
            case 'r': sb.Append('\r'); break;
            case 'b': sb.Append('\b'); break;
            case 'f': sb.Append('\f'); break;
            case 'v': sb.Append('\v'); break;
            case '0' when _pos >= _s.Length || !char.IsAsciiDigit(_s[_pos]): sb.Append('\0'); break;
            case 'x':
                if (_pos + 1 < _s.Length && char.IsAsciiHexDigit(_s[_pos]) && char.IsAsciiHexDigit(_s[_pos + 1]))
                {
                    sb.Append((char)Convert.ToInt32(_s.Substring(_pos, 2), 16));
                    _pos += 2;
                }
                else
                {
                    valid = false;
                    if (!inTemplate)
                    {
                        Error("TS1125", "Hexadecimal digit expected.", _pos - 2, _line, _pos - 2 - _lineStart + 1);
                    }
                }

                break;
            case 'u':
                _pos -= 2;
                if (inTemplate)
                {
                    int before = _diags.Count;
                    int cp = ReadUnicodeEscape();
                    if (_diags.Count > before)
                    {
                        _diags.RemoveRange(before, _diags.Count - before);
                    }

                    // a bad escape leaves the position after "\u", and the rest is read as ordinary characters
                    if (cp < 0)
                    {
                        valid = false;
                    }
                    else
                    {
                        AppendCodePoint(sb, cp);
                    }
                }
                else
                {
                    int cp = ReadUnicodeEscape();
                    if (cp < 0)
                    {
                        valid = false;
                    }
                    else
                    {
                        AppendCodePoint(sb, cp);
                    }
                }

                break;
            case '\r':
                if (_pos < _s.Length && _s[_pos] == '\n')
                {
                    _pos++;
                }

                _line++;
                _lineStart = _pos;
                break;
            case '\n' or '\u2028' or '\u2029':
                _line++;
                _lineStart = _pos;
                break;
            case >= '0' and <= '7':
                {
                    // legacy octal (strings only); templates reject
                    if (inTemplate)
                    {
                        valid = false;
                        break;
                    }

                    int v = c - '0';
                    int n = 1;
                    while (n < 3 && _pos < _s.Length && _s[_pos] is >= '0' and <= '7' && (v * 8) + (_s[_pos] - '0') <= 255)
                    {
                        v = (v * 8) + (_s[_pos] - '0');
                        _pos++;
                        n++;
                    }

                    sb.Append((char)v);
                    break;
                }

            default:
                if (c is '8' or '9' && inTemplate)
                {
                    valid = false;
                }

                sb.Append(c);
                break;
        }
    }

    // after the opening backtick or the closing brace; scans to "${" or the closing backtick.
    private void ScanTemplateChunk(ref Token t)
    {
        int start = _pos;
        var cooked = new StringBuilder();
        var raw = new StringBuilder();
        bool valid = true, closed = false;
        t.Kind = TokenKind.Template;
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (c == '`')
            {
                _pos++;
                t.IsTemplateTail = true;
                closed = true;
                break;
            }

            if (c == '$' && _pos + 1 < _s.Length && _s[_pos + 1] == '{')
            {
                _pos += 2;
                closed = true;
                break;
            }

            if (c == '\\')
            {
                int escStart = _pos;
                _pos++;
                ReadEscape(cooked, inTemplate: true, out bool ok);
                valid &= ok;
                raw.Append(_s, escStart, _pos - escStart);
                continue;
            }

            _pos++;
            if (c == '\r')
            {
                // template literals normalize CRLF/CR to LF in both cooked and raw
                if (_pos < _s.Length && _s[_pos] == '\n')
                {
                    _pos++;
                }

                _line++;
                _lineStart = _pos;
                cooked.Append('\n');
                raw.Append('\n');
                continue;
            }

            if (c is '\n' or '\u2028' or '\u2029')
            {
                _line++;
                _lineStart = _pos;
            }

            cooked.Append(c);
            raw.Append(c);
        }

        if (!closed)
        {
            Error("TS1160", "Unterminated template literal.", start - 1, t.Line, t.Column);
            t.IsTemplateTail = true;
        }

        t.Text = valid ? cooked.ToString() : null!;
        t.Raw = raw.ToString();
    }

    /// <summary>Called by the parser when the current token is the '}' closing a template substitution.</summary>
    public Token ScanTemplateContinuation(Token closeBrace)
    {
        _pos = closeBrace.Start + 1;
        var t = new Token { Start = closeBrace.Start, Line = closeBrace.Line, Column = closeBrace.Column, Text = "" };
        ScanTemplateChunk(ref t);
        t.End = _pos;
        return t;
    }

    /// <summary>Called by the parser when a '/' or '/=' token appears where an expression is expected.</summary>
    public Token ScanRegex(Token slash)
    {
        _pos = slash.Start + 1;
        bool inClass = false, closed = false;
        while (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (IsLineBreak(c))
            {
                break;
            }

            _pos++;
            if (c == '\\' && _pos < _s.Length && !IsLineBreak(_s[_pos]))
            {
                _pos++;
            }
            else if (c == '[')
            {
                inClass = true;
            }
            else if (c == ']')
            {
                inClass = false;
            }
            else if (c == '/' && !inClass)
            {
                closed = true;
                break;
            }
        }

        if (!closed)
        {
            _diags.Add(new TypeScriptDiagnostic("TS1161", "Unterminated regular expression literal.", slash.Span, Severity.Error));
        }

        while (_pos < _s.Length && IsIdPart(_s[_pos]))
        {
            _pos++;
        }

        var t = slash;
        t.Kind = TokenKind.Regex;
        t.End = _pos;
        t.Text = _s.Substring(slash.Start, _pos - slash.Start);
        return t;
    }

    /// <summary>The lexer always emits a lone '&gt;' so generics close cleanly; in operator position the parser joins it.</summary>
    public Token ScanGreater(Token gt)
    {
        _pos = gt.Start + 1;
        string[] options = [">>>=", ">>>", ">>=", ">>", ">="];
        foreach (string op in options)
        {
            if (string.CompareOrdinal(_s, gt.Start, op, 0, op.Length) == 0)
            {
                _pos = gt.Start + op.Length;
                var t = gt;
                t.Text = op;
                t.End = _pos;
                return t;
            }
        }

        return gt;
    }

    private static readonly string[] Puncts =
    [
        "...", "===", "!==", "**=", "<<=", "&&=", "||=", "??=",
        "=>", "==", "!=", "<=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "++", "--", "<<", "&&", "||", "??", "?.", "**",
        "{", "}", "(", ")", "[", "]", ";", ",", "<", ">", "+", "-", "*", "/", "%", "&", "|", "^", "!", "~", "?", ":", "=", ".", "@", "#",
    ];

    private void ScanPunct(ref Token t)
    {
        t.Kind = TokenKind.Punct;
        // '>' is always a single character here (see ScanGreater)
        if (_s[_pos] != '>')
        {
            foreach (string p in Puncts)
            {
                if (_s[_pos] == p[0] && string.CompareOrdinal(_s, _pos, p, 0, p.Length) == 0)
                {
                    if (p == "?." && _pos + 2 < _s.Length && char.IsAsciiDigit(_s[_pos + 2]))
                    {
                        continue; // a?.5:1 is a conditional
                    }

                    _pos += p.Length;
                    t.Text = p;
                    return;
                }
            }
        }
        else
        {
            _pos++;
            t.Text = ">";
            return;
        }

        Error("TS1127", $"Invalid character '{_s[_pos]}'.", _pos, t.Line, t.Column);
        t.Kind = TokenKind.Invalid;
        t.Text = _s[_pos].ToString();
        _pos++;
    }
}
