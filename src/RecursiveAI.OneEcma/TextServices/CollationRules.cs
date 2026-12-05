using System.Text;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.TextServices;

/// <summary>
/// Applies UTS #35 collation rule text (the <c>&amp;</c> reset and <c>&lt;</c>, <c>&lt;&lt;</c>,
/// <c>&lt;&lt;&lt;</c>, <c>=</c> relations, <c>;</c> and <c>,</c> shorthands, quoting and escapes, the
/// <c>[last primary ignorable]</c> position, <c>[import]</c>) to a <see cref="CollationTable"/>.
/// Settings that do not change the order of Latin text (<c>[normalization]</c>, <c>[suppressContractions]</c>)
/// are read and ignored; syntax the supported locales do not use (<c>[before]</c>, <c>/</c>, <c>|</c>,
/// <c>&lt;*</c> lists, <c>&lt;&lt;&lt;&lt;</c>, <c>[reorder]</c>) throws <see cref="NotSupportedException"/>
/// rather than collating wrongly.
/// </summary>
internal sealed class CollationRules
{
    private readonly string _text;
    private readonly CollationTable _table;
    private readonly Func<string, string?> _import;
    private int _pos;
    private Ce[] _reference = [];

    private CollationRules(string text, CollationTable table, Func<string, string?> import)
    {
        _text = text;
        _table = table;
        _import = import;
    }

    /// <summary>Applies rule text to a table.</summary>
    /// <param name="rules">UTS #35 rule syntax.</param>
    /// <param name="table">The table to extend.</param>
    /// <param name="import">Resolves the argument of <c>[import x]</c> (a locale with <c>-u-co-</c> type) to rule text, or null.</param>
    /// <exception cref="FormatException">The rules are malformed.</exception>
    /// <exception cref="NotSupportedException">The rules use syntax this collator does not implement.</exception>
    internal static void Apply(string rules, CollationTable table, Func<string, string?> import) =>
        new CollationRules(rules, table, import).Run();

    // Context-sensitive mappings, defined once every plain rule is in: the context's own elements stay, followed by the new ones.
    private readonly List<(string Prefix, string Target, Ce[] Elements)> _prefixed = [];

    private void FlushPrefixed()
    {
        foreach (var (prefix, target, elements) in _prefixed)
        {
            using var cps = new CodePointBuffer(prefix.Length + target.Length + 2);
            Normalizer.Decompose(prefix + target, false, cps);
            if (cps.Span.Length is < 2 or > CollationData.MaxPackedLength)
            {
                _table.SkippedRules++;
                continue;
            }

            _table.Define(cps.Span, [.. _table.ElementsOf(prefix), .. elements]);
        }

        _prefixed.Clear();
    }

    private void Run()
    {
        while (true)
        {
            SkipSpace();
            if (_pos >= _text.Length)
            {
                FlushPrefixed();
                return;
            }

            char c = _text[_pos];
            try
            {
                switch (c)
                {
                    case '&':
                        _pos++;
                        Reset();
                        break;
                    case '[':
                        Setting();
                        break;
                    case '<' or '=' or ';' or ',':
                        Relation();
                        break;
                    default:
                        throw Bad($"unexpected '{c}'");
                }
            }
            catch (Exception e) when (e is NotSupportedException or FormatException)
            {
                // A construct this collator does not implement (prefix contexts, quaternary relations) drops that rule and the
                // relations chained to it; the rest of the tailoring still applies.
                _table.SkippedRules++;
                SkipChain();
            }
        }
    }

    // Moves to the next reset ("&") outside quotes, so the relations that hang off a skipped rule are dropped with it.
    private void SkipChain()
    {
        _reference = [];
        bool quoted = false;
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (c == '\\')
            {
                _pos++;
            }
            else if (!quoted && c == '&')
            {
                return;
            }

            _pos++;
        }
    }

    private FormatException Bad(string what) => new($"Collation rules: {what} at offset {_pos}.");

    private void SkipSpace()
    {
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (char.IsWhiteSpace(c) || c is '\u200E' or '\u200F')
            {
                _pos++;
            }
            else if (c == '#')
            {
                while (_pos < _text.Length && _text[_pos] != '\n')
                {
                    _pos++;
                }
            }
            else
            {
                return;
            }
        }
    }

    private void Reset()
    {
        SkipSpace();
        int before = 0;
        if (_pos < _text.Length && _text[_pos] == '[')
        {
            string setting = ReadBracket();
            string body = setting[1..^1].Trim();
            if (body.StartsWith("before ", StringComparison.Ordinal))
            {
                before = body[7] - '0';
                SkipSpace();
                if (before is < 1 or > 3)
                {
                    throw Bad("[before] takes 1, 2 or 3");
                }

                if (_pos < _text.Length && _text[_pos] == '[')
                {
                    setting = ReadBracket();
                    body = setting[1..^1].Trim();
                }
                else
                {
                    goto text;
                }
            }

            _reference = Position(body);
            if (before > 0)
            {
                _reference = Before(_reference, before);
            }

            return;
        }

    text:
        string key = ReadString();
        if (key.Length == 0)
        {
            throw Bad("empty reset");
        }

        _reference = _table.ElementsOf(key);
        if (_reference.Length == 0)
        {
            throw Bad($"reset to a completely ignorable string");
        }

        if (before > 0)
        {
            _reference = Before(_reference, before);
        }
    }

    // The element just below a reference at one level: half a gap down, so the relations chained to it stay below the reference.
    private static Ce[] Before(Ce[] reference, int level)
    {
        Ce[] copy = (Ce[])reference.Clone();
        ref Ce last = ref copy[^1];
        last = level switch
        {
            1 => last with { Primary = last.Primary - (1u << (Ce.PrimaryScale - 1)) },
            2 => last with { Secondary = last.Secondary - (1u << (Ce.WeightScale - 1)) },
            _ => last with { Tertiary = last.Tertiary - (1u << (Ce.WeightScale - 1)), PlainTertiary = last.PlainTertiary - (1u << (Ce.WeightScale - 1)) },
        };
        return copy;
    }

    // Logical reset positions (UTS #35 "Logical Reset Positions").
    private Ce[] Position(string name)
    {
        CollationData root = _table.Root;
        switch (name)
        {
            case "last primary ignorable":
                // Level-1 ignorables sort after one another by secondary weight; a new element goes past the last.
                return [new Ce(0, (uint)root.LastPrimaryIgnorableSecondary << Ce.WeightScale, Ce.CommonTertiary, Ce.CommonTertiary, 0)];
            case "last tertiary ignorable":
                // A completely ignorable element: characters equated to it are skipped at every level.
                return [new Ce(0, 0, 0, 0, 0)];
            case "first primary ignorable":
                return [new Ce(0, 1u << Ce.WeightScale, Ce.CommonTertiary, Ce.CommonTertiary, 0)];
            case "last regular":
                return [new Ce((uint)root.LastRegularPrimary << Ce.PrimaryScale, Ce.CommonSecondary, Ce.CommonTertiary, Ce.CommonTertiary, 0)];
            case "last variable":
                return [new Ce((uint)root.LastVariablePrimary << Ce.PrimaryScale, Ce.CommonSecondary, Ce.CommonTertiary, Ce.CommonTertiary, Ce.VariableFlag)];
            case "first regular":
                return [new Ce(((uint)root.LastVariablePrimary + 1) << Ce.PrimaryScale, Ce.CommonSecondary, Ce.CommonTertiary, Ce.CommonTertiary, 0)];
            case "first variable":
                return [new Ce(1u << Ce.PrimaryScale, Ce.CommonSecondary, Ce.CommonTertiary, Ce.CommonTertiary, Ce.VariableFlag)];
            default:
                throw new NotSupportedException($"Collation rules: reset position [{name}] is not supported.");
        }
    }

    private void Setting()
    {
        string setting = ReadBracket();
        string body = setting[1..^1].Trim();
        int space = body.IndexOf(' ', StringComparison.Ordinal);
        string name = space < 0 ? body : body[..space];
        switch (name)
        {
            case "import":
                string target = body[(space + 1)..].Trim();
                string? text = _import(target) ?? throw new FormatException($"Collation rules: cannot import '{target}'.");
                Apply(text, _table, _import);
                _reference = [];
                break;
            case "suppressContractions":
                SuppressContractions(body[(space + 1)..]);
                break;
            case "alternate":
                _table.AlternateShifted = body.EndsWith("shifted", StringComparison.Ordinal);
                break;
            case "backwards":
                _table.BackwardsSecondary = body.EndsWith('2');
                break;
            case "caseFirst":
                _table.CaseFirst = body[(space + 1)..].Trim();
                break;
            case "reorder":
                _table.Reorder.Clear();
                _table.Reorder.AddRange(body[(space + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                break;
            case "normalization" or "suppress" or "optimize" or "strength" or "caseLevel" or "numeric" or "hiraganaQ" or "maxVariable":
                // Not needed for the order the tailorings define: normalization is always on, and strength and numeric are collator options.
                break;
            default:
                throw new NotSupportedException($"Collation rules: setting [{name}] is not supported.");
        }
    }

    // [suppressContractions [set]]: a UnicodeSet of single characters and ranges (with \uXXXX escapes).
    private void SuppressContractions(string set)
    {
        string body = set.Trim().TrimStart('[').TrimEnd(']');
        var cps = new List<int>();
        for (int i = 0; i < body.Length;)
        {
            if (char.IsWhiteSpace(body[i]))
            {
                i++;
                continue;
            }

            int from = SetChar(body, ref i);
            int to = from;
            if (i < body.Length - 1 && body[i] == '-')
            {
                i++;
                to = SetChar(body, ref i);
            }

            for (int cp = from; cp <= to; cp++)
            {
                cps.Add(cp);
            }
        }

        foreach (int cp in cps)
        {
            _table.SuppressRootContractions(cp);
        }
    }

    private static int SetChar(string s, ref int i)
    {
        if (s[i] == '\\' && i + 5 < s.Length + 1 && s[i + 1] == 'u')
        {
            int cp = Convert.ToInt32(s.Substring(i + 2, 4), 16);
            i += 6;
            return cp;
        }

        int c = char.ConvertToUtf32(s, i);
        i += char.IsSurrogatePair(s, i) ? 2 : 1;
        return c;
    }

    // Returns the text of a bracketed setting including nested brackets, and moves past it.
    private string ReadBracket()
    {
        int start = _pos;
        int depth = 0;
        while (_pos < _text.Length)
        {
            char c = _text[_pos++];
            if (c == '\\' && _pos < _text.Length)
            {
                _pos++;
            }
            else if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && --depth == 0)
            {
                return _text[start.._pos];
            }
        }

        throw Bad("unterminated '['");
    }

    private void Relation()
    {
        char c = _text[_pos];
        int level;
        bool list = false;
        if (c == '=')
        {
            _pos++;
            level = 0;
            list = Star();
        }
        else if (c == ';')
        {
            _pos++;
            level = 2;
        }
        else if (c == ',')
        {
            _pos++;
            level = 3;
        }
        else
        {
            level = 0;
            while (_pos < _text.Length && _text[_pos] == '<')
            {
                level++;
                _pos++;
            }

            if (level >= 4)
            {
                // The quaternary level only orders kana and Hangul variants for Japanese and Korean. ECMA-402 compares at most three
                // levels, so such a pair is equal there and the relation defines the same weights as its reference.
                level = 0;
            }

            list = Star();
        }

        if (_reference.Length == 0)
        {
            throw Bad("relation without a reset");
        }

        SkipSpace();
        if (list)
        {
            // <*abc-f: one relation per character, ranges by code point (UTS #35 "Collation Rules").
            foreach (string item in ReadList())
            {
                Define(level, item, null);
            }

            return;
        }

        string target = ReadString();
        if (target.Length == 0)
        {
            throw Bad("missing string after relation");
        }

        string? expansion = null;
        string? prefix = null;
        if (_pos < _text.Length && _text[_pos] == '|')
        {
            // "x|y": the string y, when it follows x (UTS #35 context-sensitive mappings).
            _pos++;
            prefix = target;
            target = ReadString();
            if (target.Length == 0)
            {
                throw Bad("missing string after '|'");
            }
        }

        if (_pos < _text.Length && _text[_pos] == '/')
        {
            _pos++;
            expansion = ReadString();
        }

        Define(level, target, expansion, prefix);
    }

    private bool Star()
    {
        if (_pos < _text.Length && _text[_pos] == '*')
        {
            _pos++;
            return true;
        }

        return false;
    }

    // The characters of a <* list: quoted and escaped characters are literal, "a-d" is a range of code points.
    private List<string> ReadList()
    {
        var items = new List<string>();
        int pendingFrom = -1;
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (char.IsWhiteSpace(c) || c is '<' or '=' or ';' or ',' or '&' or '[' or ']' or '/' or '|' or '#')
            {
                break;
            }

            if (c == '-' && items.Count > 0 && pendingFrom < 0 && _pos + 1 < _text.Length && !char.IsWhiteSpace(_text[_pos + 1]))
            {
                _pos++;
                pendingFrom = char.ConvertToUtf32(items[^1], 0);
                continue;
            }

            string one = ReadOne();
            if (pendingFrom >= 0)
            {
                int to = char.ConvertToUtf32(one, 0);
                for (int cp = pendingFrom + 1; cp <= to; cp++)
                {
                    items.Add(char.ConvertFromUtf32(cp));
                }

                pendingFrom = -1;
            }
            else
            {
                items.Add(one);
            }
        }

        return items;
    }

    // One character (or one quoted or escaped character) of a list.
    private string ReadOne()
    {
        char c = _text[_pos];
        if (c == '\'' || c == '\\')
        {
            // Reuse the string reader on exactly this unit.
            int start = _pos;
            if (c == '\'')
            {
                _pos++;
                if (_pos < _text.Length && _text[_pos] == '\'')
                {
                    _pos++;
                    return "'";
                }

                var sb = new StringBuilder();
                while (_pos < _text.Length && _text[_pos] != '\'')
                {
                    AppendQuoted(sb);
                }

                _pos++;
                return sb.ToString();
            }

            _pos = start;
            int save = _pos;
            _pos++;
            char e = _text[_pos++];
            int digits = e == 'u' ? 4 : e == 'U' ? 8 : 0;
            if (digits > 0)
            {
                int cp = Convert.ToInt32(_text.Substring(_pos, digits), 16);
                _pos += digits;
                return char.ConvertFromUtf32(cp);
            }

            _ = save;
            return e.ToString();
        }

        int len = char.IsHighSurrogate(c) && _pos + 1 < _text.Length ? 2 : 1;
        string s = _text.Substring(_pos, len);
        _pos += len;
        return s;
    }

    // Defines target relative to the current reference at the given level (0 equal, 1 primary, 2 secondary, 3 tertiary).
    private void Define(int level, string target, string? expansion, string? prefix = null)
    {
        Ce[] elements = (Ce[])_reference.Clone();
        ref Ce last = ref elements[^1];
        switch (level)
        {
            case 0:
                break;
            case 1:
                // A new primary directly above the reference; its lower levels start at the common weights.
                last = new Ce(last.Primary + 1, Ce.CommonSecondary, Ce.CommonTertiary, Ce.CommonTertiary, (byte)(last.Flags & Ce.VariableFlag));
                break;
            case 2:
                last = new Ce(last.Primary, last.Secondary + 1, Ce.CommonTertiary, Ce.CommonTertiary, (byte)(last.Flags & Ce.VariableFlag));
                break;
            default:
                last = new Ce(last.Primary, last.Secondary, last.Tertiary + 1, last.PlainTertiary + 1, (byte)(last.Flags & Ce.VariableFlag));
                break;
        }

        // Case of each tailored element comes from the letters it is written with: "Ä" is upper then lower
        // like "Ae", and a contraction written with both cases ("Ch") is mixed, ordering between "ch" and "CH".
        if (level != 0 && target.Length <= 4)
        {
            Ce[] written = _table.ElementsOf(target);
            int cased = written.Count(w => w.Primary != 0);
            int upperCount = written.Count(w => w.Primary != 0 && w.IsUpper);
            for (int i = 0; i < elements.Length; i++)
            {
                byte flags = (byte)(elements[i].Flags & Ce.VariableFlag);
                if (elements.Length == 1 && cased > 1)
                {
                    flags |= upperCount == cased ? Ce.UpperFlag : upperCount == 0 ? (byte)0 : Ce.MixedFlag;
                }
                else if (i < written.Length && written[i].Primary != 0 && written[i].IsUpper)
                {
                    flags |= Ce.UpperFlag;
                }

                elements[i] = elements[i] with { Flags = flags };
            }
        }

        Ce[] defined = elements;
        if (expansion is not null)
        {
            // "x/e": x sorts as its position followed by the elements of e.
            defined = [.. elements, .. _table.ElementsOf(expansion)];
        }

        if (prefix is not null)
        {
            _prefixed.Add((prefix, target, defined));
            _reference = elements;
            return;
        }

        using var cps = new CodePointBuffer(target.Length + 2);
        Normalizer.Decompose(target, false, cps);
        _table.Define(cps.Span, defined);
        _reference = elements;
    }

    // A string runs until whitespace or a syntax character. Quotes ('...'), '' and backslash escapes make
    // syntax characters literal.
    // One character inside quotes; unicode escapes still count as escapes there, as in CLDR rule files.
    private void AppendQuoted(StringBuilder sb)
    {
        char c = _text[_pos];
        if (c == '\\' && _pos + 1 < _text.Length && _text[_pos + 1] is 'u' or 'U')
        {
            int digits = _text[_pos + 1] == 'u' ? 4 : 8;
            if (_pos + 2 + digits <= _text.Length && int.TryParse(_text.AsSpan(_pos + 2, digits), System.Globalization.NumberStyles.AllowHexSpecifier, null, out int cp) && cp <= 0x10FFFF)
            {
                sb.Append(char.ConvertFromUtf32(cp));
                _pos += 2 + digits;
                return;
            }
        }

        sb.Append(c);
        _pos++;
    }

    private string ReadString()
    {
        var sb = new StringBuilder();
        while (_pos < _text.Length)
        {
            char c = _text[_pos];
            if (c == '\'')
            {
                _pos++;
                if (_pos < _text.Length && _text[_pos] == '\'')
                {
                    sb.Append('\'');
                    _pos++;
                    continue;
                }

                while (_pos < _text.Length && _text[_pos] != '\'')
                {
                    AppendQuoted(sb);
                }

                if (_pos >= _text.Length)
                {
                    throw Bad("unterminated quote");
                }

                _pos++;
            }
            else if (c == '\\')
            {
                _pos++;
                if (_pos >= _text.Length)
                {
                    throw Bad("dangling backslash");
                }

                char e = _text[_pos++];
                int digits = e == 'u' ? 4 : e == 'U' ? 8 : 0;
                if (digits > 0)
                {
                    if (_pos + digits > _text.Length)
                    {
                        throw Bad("short \\u escape");
                    }

                    int cp = Convert.ToInt32(_text.Substring(_pos, digits), 16);
                    _pos += digits;
                    sb.Append(char.ConvertFromUtf32(cp));
                }
                else
                {
                    sb.Append(e);
                }
            }
            else if (char.IsWhiteSpace(c) || c is '<' or '=' or ';' or ',' or '&' or '[' or ']' or '/' or '|' or '#')
            {
                break;
            }
            else
            {
                sb.Append(c);
                _pos++;
            }
        }

        return sb.ToString();
    }
}
