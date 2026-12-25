namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>What a character of TypeScript source belongs to.</summary>
public enum TextRegion
{
    /// <summary>Code, including the white space between tokens and the expression inside <c>${ }</c>.</summary>
    Code,

    /// <summary>A line comment, a block comment or a leading <c>#!</c> line, delimiters included.</summary>
    Comment,

    /// <summary>A quoted string, quotes included.</summary>
    String,

    /// <summary>The literal text of a template, with its backticks and the <c>${</c> and <c>}</c> around substitutions.</summary>
    Template,

    /// <summary>A regular expression literal, slashes and flags included.</summary>
    RegularExpression,
}

/// <summary>
/// Says whether a position in TypeScript source is code or literal text, without parsing it. Made for source that
/// is still arriving: text is appended in chunks of any size, each character is read once, and unclosed strings,
/// comments, templates and braces are normal states. It never throws on any text.
/// <para>
/// A character's region does not change when more text is appended, with one exception: a <c>/</c> that is so far the
/// last character reads as <see cref="TextRegion.Code"/> and may turn out to start a comment or a regular expression.
/// </para>
/// <para>
/// Whether <c>/</c> starts a regular expression or divides is decided from the tokens before it, not by parsing. It
/// agrees with the parser on ordinary code; a contrived form such as a regular expression on its own line after a
/// type annotation can be read as division. A wrong guess ends at the next line break at the latest, unless it hides
/// the start of a template or block comment. Memory grows with the number of literals and open brackets. An instance
/// is not safe for concurrent use.
/// </para>
/// </summary>
public sealed class TextRegionScanner
{
    private enum State : byte
    {
        Code,
        Word,
        WordEscape,
        WordEscapeU,
        WordEscapeBrace,
        Slash,
        Hash,
        LineComment,
        BlockComment,
        BlockCommentStar,
        String,
        StringEscape,
        StringEscapeCr,
        Template,
        TemplateEscape,
        TemplateDollar,
        Regex,
        RegexEscape,
        RegexClass,
        RegexClassEscape,
        RegexFlags,
    }

    private enum Open : byte
    {
        Block,
        Object,
        Paren,
        ControlParen,
        ForParen,
        Bracket,
        Substitution,
    }

    // the last significant token, when it was not a punctuator
    private const char None = '\0';
    private const char Operand = 'a';
    private const char Arrow = 'A';
    private const char Spread = 'S';

    private readonly List<int> _starts = [0];
    private readonly List<TextRegion> _regions = [TextRegion.Code];
    private readonly List<Open> _open = [];
    private readonly char[] _word = new char[12];
    private int _wordLength;
    private bool _wordIsNumber;
    private bool _afterDot;
    private string? _keyword;
    private string? _keywordBefore;
    private char _previous = None;
    private int _previousAt = -2;
    private bool _regexAllowed = true;
    private bool _allowedBeforeSign;
    private bool _newline;
    private char _quote;
    private State _state;

    /// <summary>UTF-16 units appended so far.</summary>
    public int Length { get; private set; }

    /// <summary>The region of one character of <paramref name="source"/>; reads no further than it has to.</summary>
    /// <param name="source">The whole source, or any prefix of it.</param>
    /// <param name="position">From 0 to the length of <paramref name="source"/>; see <see cref="RegionAt(int)"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is outside the source.</exception>
    public static TextRegion RegionAt(string source, int position)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, source.Length);
        var scanner = new TextRegionScanner();

        // one character more settles whether a '/' at the position starts a comment or a regular expression
        scanner.Append(source.AsSpan(0, Math.Min(source.Length, position + 2)));
        return scanner.RegionAt(position);
    }

    /// <summary>Adds the next piece of source. It may end anywhere, also inside a token.</summary>
    public void Append(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            Read(c, Length);
            Length++;
        }
    }

    /// <summary>
    /// The region of the character at <paramref name="position"/>. At <see cref="Length"/> it is the literal or comment
    /// still open there, which the next character would be part of.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is negative or past <see cref="Length"/>.</exception>
    public TextRegion RegionAt(int position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, Length);
        if (_state == State.Slash && position >= Length - 1)
        {
            return TextRegion.Code;
        }

        if (_state == State.Hash && position == 0 && Length == 1)
        {
            return TextRegion.Code;
        }

        if (position == Length)
        {
            return _state switch
            {
                State.LineComment or State.BlockComment or State.BlockCommentStar => TextRegion.Comment,
                State.String or State.StringEscape or State.StringEscapeCr => TextRegion.String,
                State.Template or State.TemplateEscape or State.TemplateDollar => TextRegion.Template,
                State.Regex or State.RegexEscape or State.RegexClass or State.RegexClassEscape => TextRegion.RegularExpression,
                _ => TextRegion.Code,
            };
        }

        int i = _starts.BinarySearch(position);
        return _regions[i >= 0 ? i : ~i - 1];
    }

    // marks everything from `at` on; `at` never goes backwards
    private void Mark(int at, TextRegion region)
    {
        if (_regions[^1] == region)
        {
            return;
        }

        if (_starts[^1] == at)
        {
            _starts.RemoveAt(_starts.Count - 1);
            _regions.RemoveAt(_regions.Count - 1);
            if (_regions.Count > 0 && _regions[^1] == region)
            {
                return;
            }
        }

        _starts.Add(at);
        _regions.Add(region);
    }

    private static bool IsLineBreak(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    private void Read(char c, int at)
    {
        DeepSource.Check();
        switch (_state)
        {
            case State.Code:
                ReadCode(c, at);
                return;

            case State.Word:
                if (Lexer.IsIdPart(c) || (c == '.' && _wordIsNumber))
                {
                    AddToWord(c);
                    Mark(at, TextRegion.Code);
                    return;
                }

                if (c == '\\')
                {
                    _wordLength = _word.Length + 1; // an escaped name is never a keyword
                    _state = State.WordEscape;
                    Mark(at, TextRegion.Code);
                    return;
                }

                EndWord();
                ReadCode(c, at);
                return;

            case State.WordEscape:
                if (c == 'u')
                {
                    _state = State.WordEscapeU;
                    return;
                }

                EndWord();
                ReadCode(c, at);
                return;

            case State.WordEscapeU:
                if (c == '{')
                {
                    _state = State.WordEscapeBrace;
                    return;
                }

                _state = State.Word;
                Read(c, at);
                return;

            case State.WordEscapeBrace:
                if (c == '}')
                {
                    _state = State.Word;
                }
                else if (!char.IsAsciiHexDigit(c))
                {
                    EndWord();
                    ReadCode(c, at);
                }

                return;

            case State.Slash:
                if (c is '/' or '*')
                {
                    Mark(at - 1, TextRegion.Comment);
                    _state = c == '/' ? State.LineComment : State.BlockComment;
                }
                else if (_regexAllowed)
                {
                    Mark(at - 1, TextRegion.RegularExpression);
                    _state = State.Regex;
                    Read(c, at);
                }
                else
                {
                    Mark(at - 1, TextRegion.Code);
                    Punctuator('/', at - 1);
                    _state = State.Code;
                    ReadCode(c, at);
                }

                return;

            case State.Hash:
                if (c == '!')
                {
                    Mark(0, TextRegion.Comment);
                    _state = State.LineComment;
                    return;
                }

                _state = State.Code;
                ReadCode(c, at);
                return;

            case State.LineComment:
                if (IsLineBreak(c))
                {
                    _state = State.Code;
                    ReadCode(c, at);
                }

                return;

            case State.BlockComment:
            case State.BlockCommentStar:
                if (c == '/' && _state == State.BlockCommentStar)
                {
                    _state = State.Code;
                    return;
                }

                _newline |= IsLineBreak(c);
                _state = c == '*' ? State.BlockCommentStar : State.BlockComment;
                return;

            case State.String:
                if (c == _quote)
                {
                    _state = State.Code;

                    // nothing divides a module specifier, so a '/' after one starts the next statement
                    bool specifier = _keyword is "from" or "import" && !_newline;
                    Literal();
                    _regexAllowed = specifier;
                }
                else if (c == '\\')
                {
                    _state = State.StringEscape;
                }
                else if (c is '\n' or '\r')
                {
                    Literal();
                    _state = State.Code;
                    ReadCode(c, at);
                }

                return;

            case State.StringEscape:
                _state = c == '\r' ? State.StringEscapeCr : State.String;
                return;

            case State.StringEscapeCr:
                _state = State.String;
                if (c != '\n')
                {
                    Read(c, at);
                }

                return;

            case State.Template:
                if (c == '`')
                {
                    _state = State.Code;
                    Literal();
                }
                else if (c == '\\')
                {
                    _state = State.TemplateEscape;
                }
                else if (c == '$')
                {
                    _state = State.TemplateDollar;
                }

                return;

            case State.TemplateEscape:
                _state = State.Template;
                return;

            case State.TemplateDollar:
                if (c == '{')
                {
                    _open.Add(Open.Substitution);
                    _state = State.Code;
                    Punctuator('(', at);
                    return;
                }

                _state = State.Template;
                Read(c, at);
                return;

            case State.Regex:
            case State.RegexClass:
                if (IsLineBreak(c))
                {
                    Literal();
                    _state = State.Code;
                    ReadCode(c, at);
                }
                else if (c == '\\')
                {
                    _state = _state == State.Regex ? State.RegexEscape : State.RegexClassEscape;
                }
                else if (_state == State.RegexClass)
                {
                    _state = c == ']' ? State.Regex : State.RegexClass;
                }
                else if (c == '[')
                {
                    _state = State.RegexClass;
                }
                else if (c == '/')
                {
                    _state = State.RegexFlags;
                }

                return;

            case State.RegexEscape:
            case State.RegexClassEscape:
                _state = _state == State.RegexEscape ? State.Regex : State.RegexClass;
                if (IsLineBreak(c))
                {
                    Read(c, at);
                }

                return;

            case State.RegexFlags:
                if (!Lexer.IsIdPart(c))
                {
                    Literal();
                    _state = State.Code;
                    ReadCode(c, at);
                }

                return;
        }
    }

    private void ReadCode(char c, int at)
    {
        switch (c)
        {
            case '/':
                // marked when the next character shows what it starts
                _state = State.Slash;
                return;
            case '"' or '\'':
                _quote = c;
                _state = State.String;
                Mark(at, TextRegion.String);
                return;
            case '`':
                _state = State.Template;
                Mark(at, TextRegion.Template);
                return;
            case '}' when _open.Count > 0:
                CloseBrace(at);
                return;
        }

        Mark(at, TextRegion.Code);
        if (IsLineBreak(c))
        {
            _newline = true;
            return;
        }

        if (c is ' ' or '\t' or '\v' or '\f' or '\u00a0' or '\ufeff' || (c > 127 && char.IsWhiteSpace(c)))
        {
            return;
        }

        if (Lexer.IsIdPart(c) || c == '\\')
        {
            _afterDot = _previous is '.' or '#';
            _wordLength = 0;
            _wordIsNumber = char.IsAsciiDigit(c);
            _state = State.Word;
            if (c == '\\')
            {
                _wordLength = _word.Length + 1;
                _state = State.WordEscape;
            }
            else
            {
                AddToWord(c);
            }

            return;
        }

        if (c == '#' && at == 0)
        {
            _state = State.Hash;
        }

        switch (c)
        {
            case '(':
                _open.Add(_keyword switch
                {
                    "if" or "while" or "with" => Open.ControlParen,
                    "for" => Open.ForParen,
                    "await" when _keywordBefore == "for" => Open.ForParen,
                    _ => Open.Paren,
                });
                break;
            case '[':
                _open.Add(Open.Bracket);
                break;
            case '{':
                _open.Add(BraceKind());
                break;
            case ')':
                {
                    bool control = false;
                    if (_open.Count > 0 && _open[^1] is Open.Paren or Open.ControlParen or Open.ForParen)
                    {
                        control = _open[^1] != Open.Paren;
                        _open.RemoveAt(_open.Count - 1);
                    }

                    Punctuator(c, at);
                    _regexAllowed = control;
                    return;
                }

            case ']':
                if (_open.Count > 0 && _open[^1] == Open.Bracket)
                {
                    _open.RemoveAt(_open.Count - 1);
                }

                Punctuator(c, at);
                _regexAllowed = false;
                return;

            case '!':
                {
                    // after an operand on the same line it is the non-null assertion, which leaves an operand
                    bool postfix = !_regexAllowed && !_newline;
                    Punctuator(c, at);
                    _regexAllowed = !postfix;
                    return;
                }

            case '+' or '-':
                if (_previous == c && _previousAt == at - 1)
                {
                    bool allowed = _allowedBeforeSign;
                    Punctuator(c, at);
                    _regexAllowed = allowed;
                    _previousAt = -2;
                    return;
                }

                _allowedBeforeSign = _regexAllowed || _newline;
                break;

            case '>' when _previous == '=' && _previousAt == at - 1:
                Punctuator(Arrow, at);
                return;

            case '.' when _previous == '.' && _previousAt == at - 1:
                Punctuator(Spread, at);
                return;
        }

        Punctuator(c, at);
    }

    private void CloseBrace(int at)
    {
        // brackets left open inside the braces are abandoned, as a parser recovering from them would
        Open closed = Open.Block;
        while (_open.Count > 0)
        {
            closed = _open[^1];
            _open.RemoveAt(_open.Count - 1);
            if (closed is Open.Block or Open.Object or Open.Substitution)
            {
                break;
            }
        }

        if (closed == Open.Substitution)
        {
            _state = State.Template;
            Mark(at, TextRegion.Template);
            return;
        }

        Mark(at, TextRegion.Code);
        Punctuator('}', at);
        _regexAllowed = closed != Open.Object;
    }

    // a '{' opens an object where an expression is expected and a block or body elsewhere
    private Open BraceKind()
    {
        if (_keyword is not null)
        {
            return _keyword is "return" or "typeof" or "delete" or "void" or "throw" or "new" or "in" or "instanceof" or "case"
                or "yield" or "await" or "default" or "of" or "as" or "satisfies" or "extends"
                ? Open.Object
                : Open.Block;
        }

        return _previous switch
        {
            None or Operand or Arrow or ';' or '{' or '}' or ')' or ']' or '>' => Open.Block,
            ':' when _open.Count == 0 || _open[^1] == Open.Block => Open.Block,
            _ => Open.Object,
        };
    }

    private void Punctuator(char c, int at)
    {
        _previous = c;
        _previousAt = at;
        _keyword = null;
        _keywordBefore = null;
        _regexAllowed = true;
        _newline = false;
    }

    private void Literal()
    {
        _previous = Operand;
        _keyword = null;
        _keywordBefore = null;
        _regexAllowed = false;
        _newline = false;
    }

    private void AddToWord(char c)
    {
        if (_wordLength < _word.Length)
        {
            _word[_wordLength] = c;
        }

        _wordLength = Math.Min(_wordLength + 1, _word.Length + 1);
    }

    private void EndWord()
    {
        _state = State.Code;
        string? keyword = _afterDot || _wordLength > _word.Length ? null : _word.AsSpan(0, _wordLength) switch
        {
            "if" => "if",
            "while" => "while",
            "with" => "with",
            "for" => "for",
            "return" => "return",
            "typeof" => "typeof",
            "delete" => "delete",
            "void" => "void",
            "throw" => "throw",
            "new" => "new",
            "in" => "in",
            "of" => "of",
            "instanceof" => "instanceof",
            "case" => "case",
            "do" => "do",
            "else" => "else",
            "yield" => "yield",
            "await" => "await",
            "extends" => "extends",
            "default" => "default",
            "break" => "break",
            "continue" => "continue",
            "debugger" => "debugger",
            "as" => "as",
            "satisfies" => "satisfies",
            "from" => "from",
            "import" => "import",
            _ => null,
        };
        string? before = _keyword;

        // `void` after ':', '|', '&' or '=>' is a return type, and a '{' after it opens the body
        bool voidType = keyword == "void" && _previous is ':' or '|' or '&' or Arrow;

        // a label named by `break` or `continue` ends the statement
        bool label = before is "break" or "continue" && !_newline;
        Literal();
        _keywordBefore = before;
        _keyword = keyword;
        _regexAllowed = keyword switch
        {
            null => label,
            "if" or "while" or "with" or "for" or "as" or "satisfies" or "from" or "import" => false,
            "of" => _open.Count > 0 && _open[^1] == Open.ForParen,
            _ => true,
        };
        if (voidType)
        {
            _keyword = null;
        }
    }
}
