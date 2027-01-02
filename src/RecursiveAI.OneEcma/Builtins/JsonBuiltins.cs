using System.Runtime.CompilerServices;
using System.Buffers;
using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>An object created by JSON.rawJSON (the [[IsRawJSON]] internal slot, ECMA-262 25.5.4).</summary>
internal sealed class JsRawJsonObject : JsObject
{
    internal JsRawJsonObject()
        : base((JsObject?)null)
    {
    }
}

/// <summary>
/// ParseJSON (ECMA-262 25.5.2.1) over a string, without recursion: arrays and objects nest on an explicit stack, so a 100000-deep
/// text parses like a flat one. Error messages follow V8's wording. When <c>record</c> is set it also builds the JSON Parse Record tree
/// (25.5.2.2) that JSON.parse's reviver uses to expose source text.
/// </summary>
internal sealed class JsonParser
{
    // What ends the run of characters a string literal holds as they are: its quote, an escape, or a control character.
    private static readonly SearchValues<char> StringStops = SearchValues.Create("\"\\\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\v\f\r\u000e\u000f\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001a\u001b\u001c\u001d\u001e\u001f");

    // Member names repeat in most documents; names up to this length are looked up before a new string is made.
    private const int SharedKeyLength = 64;

    private const int SharedKeyCount = 4096;

    private readonly string _s;
    private readonly bool _record;
    private int _pos;
    private Dictionary<string, string>? _keys;
    private Agent _agent = null!;

    internal JsonParser(string text, bool record)
    {
        _s = text;
        _record = record;
    }

    /// <summary>A JSON Parse Record: the value, the source span of a primitive, and the records of the children.</summary>
    internal sealed class ParseRecord
    {
        internal JsValue Value;
        internal int Start;
        internal int End;
        internal List<ParseRecord>? Elements;
        internal Dictionary<string, ParseRecord>? Entries;
    }

    private sealed class Frame
    {
        internal JsObject Container = null!;
        internal bool IsArray;
        internal string? Key;

        /// <summary>The key was foretold by the object's shape, so it is known not to be on the object.</summary>
        internal bool Fresh;
        internal ParseRecord? Record;
        internal int Start;
    }

    internal string Source => _s;

    /// <summary>Where the parser was when it last stopped; after a failed parse, the offset of the offending character (the length for unexpected end).</summary>
    internal int Position => _pos;

    private static JsException Error(string message) => Errors.Syntax(message);

    private static JsException UnexpectedEnd() => Error("Unexpected end of JSON input");

    private JsException At(string what) => Error(what + (what.EndsWith("JSON", StringComparison.Ordinal) ? string.Empty : " in JSON") + " at position " + _pos.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " (line " + Line(_pos) + " column " + Column(_pos) + ")");

    private string Line(int pos)
    {
        int line = 1;
        for (int i = 0; i < pos && i < _s.Length; i++)
        {
            if (_s[i] == '\n')
            {
                line++;
            }
        }

        return line.ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
    }

    private string Column(int pos)
    {
        int col = 1;
        for (int i = 0; i < pos && i < _s.Length; i++)
        {
            col = _s[i] == '\n' ? 1 : col + 1;
        }

        return col.ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
    }

    /// <summary>The generic "unexpected token" error for the character at the current position (end of input reads as "Unexpected end").</summary>
    private JsException Unexpected()
    {
        if (_pos >= _s.Length)
        {
            return UnexpectedEnd();
        }

        if (_pos == 0 && _s is "undefined" or "NaN" or "Infinity")
        {
            return Error("\"" + _s + "\" is not valid JSON");
        }

        const int Context = 10;
        string snippet;
        if (_s.Length < (2 * Context) + 1)
        {
            snippet = "\"" + _s + "\"";
        }
        else
        {
            int start = Math.Max(0, _pos - Context);
            int end = Math.Min(_s.Length, _pos + Context);
            snippet = string.Concat(start > 0 ? "...\"" : "\"", _s.AsSpan(start, end - start), end < _s.Length ? "\"..." : "\"");
        }

        return Error("Unexpected token '" + _s[_pos] + "', " + snippet + " is not valid JSON");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SkipWhite()
    {
        // Most tokens follow one another directly: nothing at or below the space then, and no loop to enter.
        if (_pos < _s.Length && _s[_pos] > ' ')
        {
            return;
        }

        SkipSpaces();
    }

    private void SkipSpaces()
    {
        while (_pos < _s.Length && _s[_pos] is ' ' or '\t' or '\n' or '\r')
        {
            _pos++;
        }
    }

    /// <summary>Parses the whole text; <paramref name="record"/> receives the root parse record when recording.</summary>
    internal JsValue Parse(out ParseRecord? record)
    {
        Agent agent = _agent = Agent.Current;
        Realm realm = agent.Realm;
        var stack = new List<Frame>();
        var spare = new Stack<Frame>();
        _pos = 0;
        SkipWhite();
        JsValue value;
        ParseRecord? rec;
        while (true)
        {
            // A value is expected at _pos.
            agent.Tick();
            if (_pos >= _s.Length)
            {
                throw UnexpectedEnd();
            }

            int start = _pos;
            char c = _s[_pos];
            bool complete = true;
            value = default;
            rec = null;
            switch (c)
            {
                case '{':
                    _pos++;
                    SkipWhite();
                    if (_pos < _s.Length && _s[_pos] == '}')
                    {
                        _pos++;
                        agent.Alloc(64);
                        value = JsValue.FromObject(realm.NewObject());
                        rec = _record ? new ParseRecord { Value = value, Start = start, End = _pos, Entries = [] } : null;
                    }
                    else
                    {
                        if (_pos >= _s.Length || _s[_pos] != '"')
                        {
                            throw At("Expected property name or '}'");
                        }

                        agent.Alloc(64);
                        var obj = realm.NewObject();
                        Frame f = NewFrame(spare, obj, false, start);
                        f.Record = _record ? new ParseRecord { Value = JsValue.FromObject(obj), Start = start, Entries = [] } : null;
                        stack.Add(f);
                        ReadMemberKey(f);
                        complete = false;
                    }

                    break;
                case '[':
                    _pos++;
                    SkipWhite();
                    agent.Alloc(64);
                    var arr = new JsArray(realm.ArrayPrototype);
                    if (_pos < _s.Length && _s[_pos] == ']')
                    {
                        _pos++;
                        value = JsValue.FromObject(arr);
                        rec = _record ? new ParseRecord { Value = value, Start = start, End = _pos, Elements = [] } : null;
                    }
                    else
                    {
                        Frame f = NewFrame(spare, arr, true, start);
                        f.Record = _record ? new ParseRecord { Value = JsValue.FromObject(arr), Start = start, Elements = [] } : null;
                        stack.Add(f);
                        complete = false;
                    }

                    break;
                case '"':
                    value = JsValue.FromString(ReadString());
                    rec = Prim(value, start);
                    break;
                case 't':
                    ExpectLiteral("true");
                    value = JsValue.True;
                    rec = Prim(value, start);
                    break;
                case 'f':
                    ExpectLiteral("false");
                    value = JsValue.False;
                    rec = Prim(value, start);
                    break;
                case 'n':
                    ExpectLiteral("null");
                    value = JsValue.Null;
                    rec = Prim(value, start);
                    break;
                default:
                    if (c == '-' || c is >= '0' and <= '9')
                    {
                        value = JsValue.FromNumber(ReadNumber());
                        rec = Prim(value, start);
                        break;
                    }

                    throw Unexpected();
            }

            if (!complete)
            {
                continue;
            }

            // A value is complete: attach it to its container, then continue with the next sibling or close containers.
            while (true)
            {
                if (stack.Count == 0)
                {
                    SkipWhite();
                    if (_pos < _s.Length)
                    {
                        throw At("Unexpected non-whitespace character after JSON");
                    }

                    record = rec;
                    return value;
                }

                Frame top = stack[^1];
                agent.Alloc(16);
                if (top.IsArray)
                {
                    ((JsArray)top.Container).Push(value);
                    top.Record?.Elements!.Add(rec!);
                }
                else
                {
                    if (top.Fresh)
                    {
                        top.Container.AddProperty(top.Key!, value, PropFlags.Default);
                    }
                    else
                    {
                        top.Container.DefineLiteralProperty(top.Key!, value);
                    }

                    if (top.Record is not null)
                    {
                        top.Record.Entries![top.Key!] = rec!;
                    }
                }

                SkipWhite();
                char n = _pos < _s.Length ? _s[_pos] : '\0';
                bool atEnd = _pos >= _s.Length;
                if (top.IsArray)
                {
                    if (!atEnd && n == ',')
                    {
                        _pos++;
                        SkipWhite();
                        break; // next element: a value is expected
                    }

                    if (!atEnd && n == ']')
                    {
                        _pos++;
                        stack.RemoveAt(stack.Count - 1);
                        spare.Push(top);
                        value = JsValue.FromObject(top.Container);
                        rec = top.Record;
                        if (rec is not null)
                        {
                            rec.End = _pos;
                        }

                        continue;
                    }

                    throw At("Expected ',' or ']' after array element");
                }

                if (!atEnd && n == ',')
                {
                    _pos++;
                    SkipWhite();
                    if (_pos >= _s.Length || _s[_pos] != '"')
                    {
                        throw At("Expected double-quoted property name");
                    }

                    ReadMemberKey(top);
                    break;
                }

                if (!atEnd && n == '}')
                {
                    _pos++;
                    stack.RemoveAt(stack.Count - 1);
                    spare.Push(top);
                    value = JsValue.FromObject(top.Container);
                    rec = top.Record;
                    if (rec is not null)
                    {
                        rec.End = _pos;
                    }

                    continue;
                }

                throw At("Expected ',' or '}' after property value");
            }
        }
    }

    private static Frame NewFrame(Stack<Frame> spare, JsObject container, bool isArray, int start)
    {
        Frame f = spare.Count > 0 ? spare.Pop() : new Frame();
        f.Container = container;
        f.IsArray = isArray;
        f.Start = start;
        f.Key = null;
        return f;
    }

    private ParseRecord? Prim(JsValue v, int start) => _record ? new ParseRecord { Value = v, Start = start, End = _pos } : null;

    /// <summary>Reads <c>"key" :</c> at the current position (which holds the opening quote) and leaves the position at the value.</summary>
    private void ReadMemberKey(Frame f)
    {
        string? expected = ReadExpectedKey(f.Container);
        f.Fresh = expected is not null;
        f.Key = expected ?? ReadString(isKey: true);
        SkipWhite();
        if (_pos >= _s.Length || _s[_pos] != ':')
        {
            throw At("Expected ':' after property name");
        }

        _pos++;
        SkipWhite();
    }

    /// <summary>
    /// The objects of one document mostly repeat their member names in order, so the key that the object's shape was given next
    /// before is tried first: a match needs no look-up in the key table, and no search of the object for a duplicate (a shape
    /// never gains a key it has). Null, with the position unmoved, when the text holds something else.
    /// </summary>
    private string? ReadExpectedKey(JsObject container)
    {
        // Only a short name: a long one from script could agree with much of the text that follows, again at every object.
        if (container.Shape.NextKey is not { Length: <= SharedKeyLength } key)
        {
            return null;
        }

        int start = _pos + 1;
        int end = start + key.Length;
        if ((uint)end >= (uint)_s.Length || _s[end] != '"')
        {
            return null;
        }

        // A name given by script can hold a quote, a backslash or a control character, which the text would have to escape.
        ReadOnlySpan<char> text = _s.AsSpan(start, key.Length);
        if (!text.SequenceEqual(key) || text.ContainsAny(StringStops))
        {
            return null;
        }

        _pos = end + 1;
        ChargeString(key);
        return key;
    }

    // The bill for a string read from the text, the same however it was found.
    private void ChargeString(string s)
    {
        _agent.Charge(s.Length >> 6);
        _agent.Alloc((s.Length * 2L) + 24);
    }

    private void ExpectLiteral(string word)
    {
        for (int i = 0; i < word.Length; i++)
        {
            if (_pos >= _s.Length || _s[_pos] != word[i])
            {
                throw Unexpected();
            }

            _pos++;
        }
    }

    private double ReadNumber()
    {
        int start = _pos;
        if (_s[_pos] == '-')
        {
            _pos++;
            if (_pos >= _s.Length || _s[_pos] is < '0' or > '9')
            {
                throw At("No number after minus sign");
            }
        }

        if (_s[_pos] == '0')
        {
            _pos++;
            if (_pos < _s.Length && _s[_pos] is >= '0' and <= '9')
            {
                throw At("Unexpected number");
            }
        }
        else
        {
            while (_pos < _s.Length && _s[_pos] is >= '0' and <= '9')
            {
                _pos++;
            }
        }

        // Up to 15 digits are exact in a double, so a plain integer needs no general conversion.
        if (_pos - start <= 15 && (_pos >= _s.Length || _s[_pos] is not ('.' or 'e' or 'E')))
        {
            bool negative = _s[start] == '-';
            long whole = 0;
            for (int i = negative ? start + 1 : start; i < _pos; i++)
            {
                whole = (whole * 10) + (_s[i] - '0');
            }

            return negative ? -(double)whole : whole;
        }

        if (_pos < _s.Length && _s[_pos] == '.')
        {
            _pos++;
            if (_pos >= _s.Length || _s[_pos] is < '0' or > '9')
            {
                throw At("Unterminated fractional number");
            }

            while (_pos < _s.Length && _s[_pos] is >= '0' and <= '9')
            {
                _pos++;
            }
        }

        if (_pos < _s.Length && _s[_pos] is 'e' or 'E')
        {
            _pos++;
            if (_pos < _s.Length && _s[_pos] is '+' or '-')
            {
                _pos++;
            }

            if (_pos >= _s.Length || _s[_pos] is < '0' or > '9')
            {
                throw At("Exponent part is missing a number");
            }

            while (_pos < _s.Length && _s[_pos] is >= '0' and <= '9')
            {
                _pos++;
            }
        }

        return double.Parse(_s.AsSpan(start, _pos - start), System.Globalization.NumberStyles.Float, System.Globalization.NumberFormatInfo.InvariantInfo);
    }

    private string SharedKey(int start, int length)
    {
        if (length > SharedKeyLength)
        {
            return _s.Substring(start, length);
        }

        _keys ??= new Dictionary<string, string>(StringComparer.Ordinal);
        ReadOnlySpan<char> text = _s.AsSpan(start, length);
        if (_keys.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out string? known))
        {
            return known;
        }

        string key = text.ToString();
        if (_keys.Count < SharedKeyCount)
        {
            _keys.Add(key, key);
        }

        return key;
    }

    /// <summary>Reads a string literal; the position is at the opening quote on entry and after the closing quote on exit.</summary>
    private string ReadString(bool isKey = false)
    {
        _pos++;
        int start = _pos;
        // Fast path: no escapes.
        int stop = _s.AsSpan(start).IndexOfAny(StringStops);
        _pos = stop < 0 ? _s.Length : start + stop;
        if (_pos < _s.Length)
        {
            char c = _s[_pos];
            if (c == '"')
            {
                string res = isKey ? SharedKey(start, _pos - start) : _s.Substring(start, _pos - start);
                _pos++;
                ChargeString(res);
                return res;
            }

            if (c != '\\')
            {
                throw At("Bad control character in string literal");
            }
        }

        var sb = new StringBuilder();
        sb.Append(_s, start, _pos - start);
        while (true)
        {
            if (_pos >= _s.Length)
            {
                throw At("Unterminated string");
            }

            char c = _s[_pos];
            if (c == '"')
            {
                _pos++;
                _agent.Charge(sb.Length >> 6);
                _agent.Alloc((sb.Length * 2L) + 24);
                return sb.ToString();
            }

            if (c < 0x20)
            {
                throw At("Bad control character in string literal");
            }

            if (c != '\\')
            {
                sb.Append(c);
                _pos++;
                continue;
            }

            _pos++;
            if (_pos >= _s.Length)
            {
                throw UnexpectedEnd();
            }

            char e = _s[_pos];
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    int code = 0;
                    for (int k = 1; k <= 4; k++)
                    {
                        _pos++;
                        int d = _pos < _s.Length ? NumberConv.DigitValue(_s[_pos]) : -1;
                        if (d < 0 || d > 15)
                        {
                            throw At("Bad Unicode escape");
                        }

                        code = (code << 4) | d;
                    }

                    sb.Append((char)code);
                    break;
                default:
                    throw At("Bad escaped character");
            }

            _pos++;
        }
    }
}

/// <summary>JSON (ECMA-262 25.5), including JSON.rawJSON, JSON.isRawJSON and the reviver's source text access.</summary>
internal static partial class Builtins
{
    private static void SetupMathJson(Realm r)
    {
        SetupMath(r);
        SetupJson(r);
    }

    private static void SetupJson(Realm r)
    {
        var json = r.NewObject();
        r.Global.DefineDirect("JSON", JsValue.FromObject(json), PropFlags.Hidden);
        json.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("JSON"), PropFlags.Configurable);
        r.Method(json, "parse", 2, (t, a, nt) =>
        {
            string text = Ops.ToStr(A(a, 0));
            JsValue reviver = A(a, 1);
            bool revive = Ops.IsCallable(reviver);
            Cost(text.Length);
            var parser = new JsonParser(text, revive);
            JsValue unfiltered = parser.Parse(out JsonParser.ParseRecord? snapshot);
            if (!revive)
            {
                return unfiltered;
            }

            JsObject root = r.NewObject();
            root.CreateDataPropertyOrThrow(string.Empty, unfiltered);
            return Internalize(r, root, reviver, parser.Source, snapshot);
        });
        r.Method(json, "stringify", 3, (t, a, nt) => Stringify(r, A(a, 0), A(a, 1), A(a, 2)));
        r.Method(json, "rawJSON", 1, (t, a, nt) =>
        {
            string s = Ops.ToStr(A(a, 0));
            if (s.Length == 0)
            {
                throw Errors.Syntax("Invalid value for JSON.rawJSON");
            }

            static bool Edge(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '"';
            if (!(Edge(s[0]) || s[0] == '-'))
            {
                throw Errors.Syntax("Unexpected token '" + s[0] + "', " + (s.Length < 21 ? "\"" + s + "\"" : "\"" + s[..10] + "\"...") + " is not valid JSON");
            }

            if (!Edge(s[^1]))
            {
                throw Errors.Syntax("Unexpected token '" + s[^1] + "', " + (s.Length < 21 ? "\"" + s + "\"" : "...\"" + s[^10..] + "\"") + " is not valid JSON");
            }

            new JsonParser(s, false).Parse(out _);
            var o = new JsRawJsonObject();
            o.CreateDataPropertyOrThrow("rawJSON", Ops.Str(s));
            SetIntegrity(JsValue.FromObject(o), true);
            return JsValue.FromObject(o);
        });
        r.Method(json, "isRawJSON", 1, (t, a, nt) => Ops.Bool(A(a, 0).Ref is JsRawJsonObject));
    }

    /// <summary>One suspended InternalizeJSONProperty (25.5.2.4) call.</summary>
    private sealed class ReviveFrame
    {
        internal JsObject Holder = null!;
        internal string Name = null!;
        internal JsValue Val;
        internal JsObject Context = null!;
        internal JsonParser.ParseRecord? Record;
        internal bool IsArray;
        internal long Len;
        internal long Index;
        internal List<string>? Keys;
        internal string? Pending;

        internal void Recycle()
        {
            Val = default;
            Record = null;
            IsArray = false;
            Len = 0;
            Index = 0;
            Keys = null;
            Pending = null;
        }
    }

    /// <summary>InternalizeJSONProperty without recursion: the walk over the parsed value keeps its own stack.</summary>
    private static JsValue Internalize(Realm r, JsObject root, JsValue reviver, string source, JsonParser.ParseRecord? snapshot)
    {
        var stack = new List<ReviveFrame>();

        // Finished frames are used again, so that a value costs no frame of its own.
        var spare = new Stack<ReviveFrame>();
        ReviveFrame Enter(JsObject holder, string name, JsonParser.ParseRecord? rec)
        {
            Agent.Current.Tick();
            ReviveFrame f = spare.Count > 0 ? spare.Pop() : new ReviveFrame();
            f.Holder = holder;
            f.Name = name;
            f.Record = rec;
            f.Val = holder.Get(name);
            f.Context = r.NewObject();
            if (rec is not null && Ops.SameValue(rec.Value, f.Val))
            {
                if (!f.Val.IsObject)
                {
                    f.Context.CreateDataPropertyOrThrow("source", SourceText(source, rec));
                }
            }
            else
            {
                f.Record = null;
            }

            if (f.Val.Ref is JsObject vo)
            {
                f.IsArray = Ops.IsArray(f.Val);
                if (f.IsArray)
                {
                    f.Len = Ops.LengthOfArrayLike(vo);
                }
                else
                {
                    f.Keys = EnumerableOwnStringKeys(vo);
                }
            }

            return f;
        }

        stack.Add(Enter(root, string.Empty, snapshot));
        JsValue returned = default;
        bool haveReturn = false;
        while (true)
        {
            ReviveFrame f = stack[^1];
            if (haveReturn)
            {
                // The child call for f.Pending finished with `returned`.
                JsObject vo = (JsObject)f.Val.Ref!;
                if (returned.IsUndefined)
                {
                    vo.Delete(new PropertyKey(f.Pending!));
                }
                else
                {
                    vo.CreateDataProperty(new PropertyKey(f.Pending!), returned);
                }

                haveReturn = false;
            }

            if (f.Val.Ref is JsObject)
            {
                string? next = null;
                JsonParser.ParseRecord? childRec = null;
                if (f.IsArray)
                {
                    if (f.Index < f.Len)
                    {
                        next = Ops.NumberToStr(f.Index);
                        List<JsonParser.ParseRecord>? els = f.Record?.Elements;
                        childRec = els is not null && f.Index < els.Count ? els[(int)f.Index] : null;
                        f.Index++;
                    }
                }
                else if (f.Index < f.Keys!.Count)
                {
                    next = f.Keys[(int)f.Index++];
                    JsonParser.ParseRecord? found = null;
                    f.Record?.Entries?.TryGetValue(next, out found);
                    childRec = found;
                }

                if (next is not null)
                {
                    f.Pending = next;
                    stack.Add(Enter((JsObject)f.Val.Ref!, next, childRec));
                    continue;
                }
            }

            // All children done: call the reviver.
            JsValue result = Ops.Call(reviver, JsValue.FromObject(f.Holder), [Ops.Str(f.Name), f.Val, JsValue.FromObject(f.Context)]);
            stack.RemoveAt(stack.Count - 1);
            if (stack.Count == 0)
            {
                return result;
            }

            f.Recycle();
            spare.Push(f);

            returned = result;
            haveReturn = true;
        }
    }

    /// <summary>
    /// The source text of a primitive, for <c>context.source</c>. Most revivers never read it, so a long text is not copied until
    /// something needs its characters, and the usual short ones are strings there already are.
    /// </summary>
    private static JsValue SourceText(string source, JsonParser.ParseRecord rec)
    {
        int length = rec.End - rec.Start;
        if (length >= SliceRope.Shortest)
        {
            return JsValue.FromRope(new SliceRope(source, rec.Start, length));
        }

        JsValue v = rec.Value;
        string? known = v.IsNull ? "null" : v.IsBoolean ? (JsValue.Truthy(v) ? "true" : "false") : null;

        // Only an integer below 1024 has its text ready; its source may still be written another way ("1e2").
        if (v.IsNumber && v.Num is >= 0 and < 1024 && v.Num == (int)v.Num)
        {
            known = Ops.NumberToStr(v.Num);
        }

        ReadOnlySpan<char> text = source.AsSpan(rec.Start, length);
        return Ops.Str(known is not null && text.SequenceEqual(known) ? known : text.ToString());
    }

    /// <summary>EnumerableOwnProperties (7.3.23) with kind key, restricted to string keys.</summary>
    private static List<string> EnumerableOwnStringKeys(JsObject o)
    {
        var keys = new List<PropertyKey>();
        o.OwnKeys(keys);
        var res = new List<string>(keys.Count);
        foreach (PropertyKey k in keys)
        {
            if (k.Ref is string s && o.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable)
            {
                res.Add(s);
            }
        }

        return res;
    }

    // ---- JSON.stringify ----------------------------------------------------------------------------------------------

    // Characters of the largest builder kept for the next JSON.stringify.
    private const int MaxSpareJson = 16 * 1024;

    private sealed class StringifyFrame
    {
        internal JsObject Obj = null!;
        internal bool IsArray;
        internal IReadOnlyList<string>? Keys;

        /// <summary>The object's shape when its keys are the shape's own, in slot order; null when they were listed the long way.</summary>
        internal Shape? Plain;
        internal long Len;
        internal long I;
        internal bool Any;
        internal string Stepback = null!;
        internal string Indent = null!;
        internal string CurKey = string.Empty;
    }

    private static JsValue Stringify(Realm r, JsValue value, JsValue replacer, JsValue space)
    {
        JsValue replacerFn = default;
        List<string>? propertyList = null;
        if (replacer.Ref is JsObject ro)
        {
            if (ro.IsCallable)
            {
                replacerFn = replacer;
            }
            else if (Ops.IsArray(replacer))
            {
                propertyList = [];
                long len = Ops.LengthOfArrayLike(ro);
                for (long k = 0; k < len; k++)
                {
                    JsValue v = ro.Get(StrIdx(k));
                    string? item = null;
                    if (v.IsString)
                    {
                        item = v.AsString;
                    }
                    else if (v.IsNumber)
                    {
                        item = Ops.NumberToStr(v.Num);
                    }
                    else if (v.Ref is JsStringObject or JsPrimitiveObject { ClassName: "Number" })
                    {
                        item = Ops.ToStr(v);
                    }

                    if (item is not null && !propertyList.Contains(item))
                    {
                        propertyList.Add(item);
                    }
                }
            }
        }

        if (space.Ref is JsPrimitiveObject { ClassName: "Number" })
        {
            space = Ops.Num(Ops.ToNumber(space));
        }
        else if (space.Ref is JsStringObject)
        {
            space = Ops.Str(Ops.ToStr(space));
        }

        string gap = string.Empty;
        if (space.IsNumber)
        {
            double n = Math.Min(10, Ops.ToIntegerOrInfinity(space));
            gap = n < 1 ? string.Empty : new string(' ', (int)n);
        }
        else if (space.IsString)
        {
            string sp = space.AsString;
            gap = sp.Length <= 10 ? sp : sp[..10];
        }

        JsObject wrapper = r.NewObject();
        wrapper.CreateDataPropertyOrThrow(string.Empty, value);
        Agent agent = Agent.Current;
        // One builder serves every call; a toJSON, getter or replacer that stringifies gets its own.
        StringBuilder sb = agent.SpareJson ?? new StringBuilder();
        agent.SpareJson = null;
        var stack = new List<StringifyFrame>();
        // Finished frames, used again for the next container.
        Stack<StringifyFrame>? spare = null;
        var inStack = new HashSet<JsObject>(ReferenceEqualityComparer.Instance);
        Dictionary<Shape, List<string>>? keysByShape = null;
        int limit = agent.Limits.MaxStringLength;
        long charged = 0; // characters of the builder already billed to the allocation budget

        // Steps 1-4 and the type dispatch of SerializeJSONProperty (25.5.4.2). Returns false for "undefined".
        bool Resolve(JsObject holder, string key, JsValue? own, out JsValue v)
        {
            agent.Tick();
            v = own ?? holder.Get(key);
            if (v.Ref is JsObject or System.Numerics.BigInteger)
            {
                JsValue toJson = Ops.GetV(v, "toJSON");
                if (Ops.IsCallable(toJson))
                {
                    v = Ops.Call(toJson, v, [Ops.Str(key)]);
                }
            }

            if (!replacerFn.IsUndefined)
            {
                v = Ops.Call(replacerFn, JsValue.FromObject(holder), [Ops.Str(key), v]);
            }

            if (v.Ref is JsObject vo)
            {
                if (vo is JsRawJsonObject)
                {
                    return true;
                }

                if (vo is JsPrimitiveObject { ClassName: "Number" })
                {
                    v = Ops.Num(Ops.ToNumber(v));
                }
                else if (vo is JsStringObject)
                {
                    v = Ops.Str(Ops.ToStr(v));
                }
                else if (vo is JsPrimitiveObject { ClassName: "Boolean" or "BigInt" } pw)
                {
                    v = pw.Value;
                }
            }

            if (v.Ref is JsSymbol || v.IsUndefined)
            {
                return false;
            }

            return !(v.Ref is JsObject fo && fo.IsCallable);
        }

        // Objects in one document mostly share a few layouts. A layout that is not a dictionary never changes, so the keys
        // found for it hold for every ordinary object that has it, whatever toJSON and getters do in between.
        IReadOnlyList<string> KeysOf(JsObject obj, out Shape? plain)
        {
            Shape shape = obj.Shape;
            plain = null;

            // While the object keeps such a shape, reading slot i is all that [[Get]] of key i would do.
            if (obj.PlainKeys is { } names)
            {
                plain = shape;
                return names;
            }

            if (obj.GetType() != typeof(JsObject) || obj.Lazy || shape.IsDictionary)
            {
                return EnumerableOwnStringKeys(obj);
            }

            keysByShape ??= [];
            if (!keysByShape.TryGetValue(shape, out List<string>? known))
            {
                keysByShape[shape] = known = EnumerableOwnStringKeys(obj);
            }

            return known;
        }

        // Writes a resolved value; containers push a frame.
        void Emit(JsValue v, string indent)
        {
            switch (v.Ref)
            {
                case string or Rope:
                    Quote(sb, v.AsString);
                    return;
                case System.Numerics.BigInteger:
                    throw Errors.Type("Do not know how to serialize a BigInt");
                case JsRawJsonObject raw:
                    sb.Append(raw.Get("rawJSON").AsString);
                    return;
                case JsObject obj:
                    if (!inStack.Add(obj))
                    {
                        throw CircularError(stack, obj);
                    }

                    StringifyFrame f = spare is { Count: > 0 } ? spare.Pop() : new StringifyFrame();
                    f.Obj = obj;
                    f.Stepback = indent;
                    f.Indent = indent + gap;
                    f.IsArray = false;
                    f.Keys = null;
                    f.Plain = null;
                    f.Len = 0;
                    f.I = 0;
                    f.Any = false;
                    f.CurKey = string.Empty;
                    if (Ops.IsArray(v))
                    {
                        f.IsArray = true;
                        f.Len = Ops.LengthOfArrayLike(obj);
                        sb.Append('[');
                    }
                    else
                    {
                        f.Keys = propertyList ?? KeysOf(obj, out f.Plain);
                        sb.Append('{');
                    }

                    agent.Alloc(96);
                    stack.Add(f);
                    return;
                default:
                    if (v.IsNumber)
                    {
                        AppendNumber(sb, v.Num);
                    }
                    else
                    {
                        sb.Append(v.IsNull ? "null" : v.IsTrue ? "true" : "false");
                    }

                    return;
            }
        }

        if (!Resolve(wrapper, string.Empty, null, out JsValue rootValue))
        {
            return default;
        }

        Emit(rootValue, string.Empty);
        while (stack.Count > 0)
        {
            StringifyFrame f = stack[^1];
            if (sb.Length > limit)
            {
                throw Errors.Range("Invalid string length");
            }

            if (sb.Length > charged)
            {
                agent.Alloc((sb.Length - charged) * 2L);
                charged = sb.Length;
            }

            if (f.IsArray)
            {
                if (f.I < f.Len)
                {
                    if (f.I > 0)
                    {
                        sb.Append(',');
                    }

                    if (gap.Length > 0)
                    {
                        sb.Append('\n').Append(f.Indent);
                    }

                    f.CurKey = Ops.NumberToStr(f.I);

                    // An element the array holds itself is what [[Get]] finds.
                    JsValue? own = f.Obj is JsArray array && f.I < uint.MaxValue && array.TryGetDense((uint)f.I, out JsValue element) ? element : null;
                    f.I++;
                    if (Resolve(f.Obj, f.CurKey, own, out JsValue ev))
                    {
                        Emit(ev, f.Indent);
                    }
                    else
                    {
                        sb.Append("null");
                    }

                    continue;
                }

                if (f.Len > 0 && gap.Length > 0)
                {
                    sb.Append('\n').Append(f.Stepback);
                }

                sb.Append(']');
            }
            else
            {
                if (f.I < f.Keys!.Count)
                {
                    int index = (int)f.I++;
                    string key = f.Keys[index];
                    f.CurKey = key;

                    // toJSON, a getter or the replacer may have changed the object since its keys were taken: then its shape is another.
                    JsValue? own = f.Plain is { } shape && ReferenceEquals(f.Obj.Shape, shape) ? f.Obj.Slots[index] : null;
                    if (Resolve(f.Obj, key, own, out JsValue ev))
                    {
                        if (f.Any)
                        {
                            sb.Append(',');
                        }

                        f.Any = true;
                        if (gap.Length > 0)
                        {
                            sb.Append('\n').Append(f.Indent);
                        }

                        Quote(sb, key);
                        sb.Append(':');
                        if (gap.Length > 0)
                        {
                            sb.Append(' ');
                        }

                        Emit(ev, f.Indent);
                    }

                    continue;
                }

                if (f.Any && gap.Length > 0)
                {
                    sb.Append('\n').Append(f.Stepback);
                }

                sb.Append('}');
            }

            inStack.Remove(f.Obj);
            stack.RemoveAt(stack.Count - 1);
            (spare ??= new()).Push(f);
        }

        if (sb.Length > limit)
        {
            throw Errors.Range("Invalid string length");
        }

        agent.Alloc(sb.Length * 2L); // the final string; the builder's chunks were billed as they grew
        string text = sb.ToString();
        if (sb.Capacity <= MaxSpareJson)
        {
            agent.SpareJson = sb.Clear();
        }

        return Ops.Str(text);
    }

    private static void AppendNumber(StringBuilder sb, double d)
    {
        // An integer in int range prints as its digits (negative zero as "0"), written without making a string.
        int whole = (int)d;
        Span<char> digits = stackalloc char[16];
        if (whole == d && whole.TryFormat(digits, out int written, default, Inv))
        {
            sb.Append(digits[..written]);
        }
        else
        {
            sb.Append(double.IsFinite(d) ? Ops.NumberToStr(d) : "null");
        }
    }

    // The ASCII characters a JSON string holds as they are. A string of nothing else is appended whole. The span range tests
    // (ContainsAnyInRange and the like) can box a char on every call in precompiled or not yet optimized code.
    private static readonly SearchValues<char> PlainAscii = SearchValues.Create(" !#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~\u007f");

    /// <summary>QuoteJSONString (25.5.4.3): lone surrogates are escaped so the output is well-formed.</summary>
    private static void Quote(StringBuilder sb, string s)
    {
        Cost(s.Length);
        sb.Append('"');
        ReadOnlySpan<char> text = s;
        if (!text.ContainsAnyExcept(PlainAscii))
        {
            sb.Append(text).Append('"');
            return;
        }

        int run = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool plain = c >= 0x20 && c != '"' && c != '\\' && !char.IsSurrogate(c);
            if (plain)
            {
                run++;
                continue;
            }

            sb.Append(s, i - run, run);
            run = 0;
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        sb.Append(c).Append(s[i + 1]);
                        i++;
                    }
                    else
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", Inv));
                    }

                    break;
            }
        }

        sb.Append(s, s.Length - run, run).Append('"');
    }

    /// <summary>The TypeError for a cycle, with the path from the first object of the cycle to the repeated one.</summary>
    private static JsException CircularError(List<StringifyFrame> stack, JsObject repeated)
    {
        int start = stack.FindIndex(f => ReferenceEquals(f.Obj, repeated));
        var sb = new StringBuilder("Converting circular structure to JSON\n    --> starting at object with constructor '").Append(ConstructorLabel(repeated)).Append('\'');
        int last = stack.Count - 1;
        // Steps from stack[start] down to stack[last]: each names the key in frame i that leads to frame i+1.
        var lines = new List<string>();
        for (int i = start; i < last; i++)
        {
            lines.Add("    |     " + KeyLabel(stack[i]) + " -> object with constructor '" + ConstructorLabel(stack[i + 1].Obj) + "'");
        }

        if (lines.Count > 3)
        {
            lines = [lines[0], lines[1], "    |     ...", lines[^1]];
        }

        foreach (string l in lines)
        {
            sb.Append('\n').Append(l);
        }

        sb.Append("\n    --- ").Append(KeyLabel(stack[last])).Append(" closes the circle");
        return Errors.Type(sb.ToString());
    }

    private static string KeyLabel(StringifyFrame f) => f.IsArray ? "index " + f.CurKey : "property '" + f.CurKey + "'";

    /// <summary>The constructor name shown in circular-structure errors, found without running user code.</summary>
    private static string ConstructorLabel(JsObject o)
    {
        int links = 0;
        for (JsObject? p = o; p is not null; p = p.GetPrototypeOf())
        {
            Agent.Link(ref links);
            if (p.GetOwnProperty("constructor", out PropertyDescriptor d))
            {
                if (d.IsData && d.Value.Ref is JsObject c && c.GetOwnProperty("name", out PropertyDescriptor nd) && nd.IsData && nd.Value.IsString && nd.Value.AsString.Length > 0)
                {
                    return nd.Value.AsString;
                }

                break;
            }
        }

        return "Object";
    }
}
