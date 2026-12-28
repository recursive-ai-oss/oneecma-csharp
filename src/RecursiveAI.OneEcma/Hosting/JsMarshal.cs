using RecursiveAI.OneEcma.Runtime;
using System.Runtime.ExceptionServices;
using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// Tracks one conversion of a script value to a .NET value and, on failure, builds the precise TypeError: the .NET member, the argument
/// path (<c>order.lineItems[2].price</c>), what was expected and what was found. Generated binding code uses it; it has no use outside that.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct JsConv
{
    private readonly JsRealm _realm;
    private readonly string _member;
    private readonly string _signature;
    private string _root;
    private bool _isResult;
    private List<string>? _segments;
    private string? _expected;
    private JsValue _actual;
    private string? _unknownProperty;
    private IReadOnlyList<string>? _known;
    private bool _missing;
    private string? _hint;
    private int _depth;

    /// <summary>Starts a conversion context for one host call.</summary>
    /// <param name="realm">The realm the call runs in.</param>
    /// <param name="member">The .NET member, such as <c>Shop.OrderApi.AddOrder</c>.</param>
    /// <param name="signature">The member with its parameters, such as <c>Shop.OrderApi.AddOrder(Order order)</c>.</param>
    public JsConv(JsRealm realm, string member, string signature)
    {
        _realm = realm;
        _member = member;
        _signature = signature;
        _root = string.Empty;
    }

    /// <summary>The realm the call runs in.</summary>
    public readonly JsRealm Realm => _realm;

    /// <summary>The .NET member being called.</summary>
    public readonly string Member => _member;

    /// <summary>The member with its parameters.</summary>
    public readonly string Signature => _signature;

    /// <summary>Begins converting the argument named <paramref name="name"/>.</summary>
    public void Arg(string name)
    {
        _root = name;
        _isResult = false;
        _segments = null;
    }

    /// <summary>Begins converting the value a callback returned to .NET.</summary>
    public void Result(string callbackName)
    {
        _root = callbackName;
        _isResult = true;
        _segments = null;
    }

    /// <summary>Records that the value is not what the .NET type needs. Always returns false.</summary>
    /// <param name="expected">What was expected, as in <c>a number (System.Decimal)</c>.</param>
    /// <param name="actual">The script value found.</param>
    /// <param name="hint">An extra suggestion for the help line, or null.</param>
    public bool Fail(string expected, JsValue actual, string? hint = null)
    {
        _hint = hint;
        _expected = expected;
        _actual = actual;
        _missing = false;
        return false;
    }

    /// <summary>Enters one level of nested data. Returns false (failure recorded) past the nesting limit, so a cyclic or very deep script value cannot overflow the stack.</summary>
    /// <param name="value">The value at this level.</param>
    public bool Enter(JsValue value)
    {
        if (++_depth > JsMarshal.MaxDepth)
        {
            return Fail("data nested less than " + JsMarshal.MaxDepth.ToString(NumberFormatInfo.InvariantInfo) + " levels deep", value);
        }

        return true;
    }

    /// <summary>Leaves a level entered with <see cref="Enter"/>.</summary>
    public void Leave() => _depth--;

    /// <summary>Records that a required value is absent. Always returns false.</summary>
    public bool Missing(string expected)
    {
        _expected = expected;
        _actual = default;
        _missing = true;
        return false;
    }

    /// <summary>Records an unknown property of an object that rejects them. Always returns false.</summary>
    public bool Unknown(string property, IReadOnlyList<string> known)
    {
        _unknownProperty = property;
        _known = known;
        return false;
    }

    /// <summary>Notes that the failure is inside property <paramref name="name"/> of the value being converted. Always returns false.</summary>
    public bool InProperty(string name)
    {
        (_segments ??= []).Add(name);
        return false;
    }

    /// <summary>Notes that the failure is inside element <paramref name="index"/>. Always returns false.</summary>
    public bool InIndex(int index)
    {
        (_segments ??= []).Add("[" + index.ToString(NumberFormatInfo.InvariantInfo) + "]");
        return false;
    }

    /// <summary>The path to the failing value, such as <c>order.lineItems[2].price</c>.</summary>
    public readonly string Path
    {
        get
        {
            var sb = new StringBuilder(_root);
            if (_segments is not null)
            {
                for (int i = _segments.Count - 1; i >= 0; i--)
                {
                    if (!_segments[i].StartsWith('['))
                    {
                        sb.Append('.');
                    }

                    sb.Append(_segments[i]);
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>Builds the TypeError for the recorded failure. Throw the result.</summary>
    public readonly JsException ToException()
    {
        string path = Path;
        string what = _isResult
            ? "the value returned by callback '" + _root + "'" + (_segments is { Count: > 0 } ? " (at " + path.Replace(_root, "result", StringComparison.Ordinal) + ")" : string.Empty)
            : "argument '" + path + "'";
        string message;
        string label;
        var help = new List<string>();
        if (_unknownProperty is not null)
        {
            message = _member + ": " + what + " has no property '" + _unknownProperty + "'";
            label = "unknown property '" + _unknownProperty + "' in `" + path + "`";
            string? near = JsMarshal.Nearest(_unknownProperty, _known!);
            if (near is not null)
            {
                help.Add("did you mean '" + near + "'?");
            }

            if (_known!.Count > 0)
            {
                help.Add("it accepts: " + string.Join(", ", _known));
            }
        }
        else if (_missing)
        {
            message = _member + ": " + what + " is missing; expected " + _expected;
            label = "`" + path + "` is missing";
            help.Add("pass " + _expected + (_segments is null ? " for '" + _root + "'" : " as '" + path + "'"));
        }
        else
        {
            string actual = JsMarshal.Describe(_actual);
            message = _member + ": " + what + " must be " + _expected + ", got " + actual;
            label = (_isResult ? "callback '" + _root + "' returned " : "`" + path + "` is ") + actual + ", expected " + _expected;
            string? fix = JsMarshal.HelpFor(_expected!, _actual);
            if (_hint is not null)
            {
                help.Add(_hint);
            }

            if (fix is not null)
            {
                help.Add(fix);
            }
        }

        JsException ex = Errors.Make("TypeError", message);
        var info = new HostErrorInfo { PrimaryLabel = label };
        info.Help.AddRange(help);
        info.Notes.Add("host function: " + _signature);
        info.HostFrames.Add(new StackFrameInfo(_member, new Text.SourceText(string.Empty, _member), new Text.Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        return ex;
    }
}

/// <summary>Converts a conversion callback result: tries to turn a script value into a .NET value, recording the failure in <paramref name="conv"/>.</summary>
/// <typeparam name="T">The .NET type.</typeparam>
/// <param name="value">The script value.</param>
/// <param name="conv">The conversion context.</param>
/// <param name="result">The converted value when the call returns true.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate bool JsTryConvert<T>(JsValue value, ref JsConv conv, out T result);

/// <summary>
/// Conversions between script values and .NET values for generated host bindings. Conversions are strict: a number is not accepted where
/// a string is expected, so a wrong argument is an error that says so instead of a silent coercion. The members are public so generated
/// code in other assemblies can call them; they are not meant to be called by hand.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class JsMarshal
{
    private const double MaxSafe = 9007199254740991d;

    /// <summary>The deepest nesting of by-value types converted in either direction. Only by-value types can refer to themselves, so they are the ones counted.</summary>
    public const int MaxDepth = 64;

    [ThreadStatic]
    private static int t_toJsDepth;

    /// <summary>Enters one level of a .NET value being copied to script; throws a RangeError past <see cref="MaxDepth"/> (a cyclic object graph).</summary>
    public static void EnterToJs()
    {
        if (++t_toJsDepth > MaxDepth)
        {
            t_toJsDepth = 0;
            throw Errors.Range("Maximum nesting depth exceeded while copying a .NET value to script (is the data cyclic?)");
        }
    }

    /// <summary>Leaves a level entered with <see cref="EnterToJs"/>.</summary>
    public static void LeaveToJs()
    {
        if (t_toJsDepth > 0)
        {
            t_toJsDepth--;
        }
    }

    // ---- describing values ---------------------------------------------------------------------

    /// <summary>A short description of a value for messages.</summary>
    public static string Describe(JsValue v)
    {
        if (v.IsUndefined)
        {
            return "undefined";
        }

        if (v.IsNull)
        {
            return "null";
        }

        if (v.IsNumber)
        {
            return "number " + Ops.NumberToStr(v.AsNumber);
        }

        if (v.IsString)
        {
            string s = v.AsString;
            return "string \"" + (s.Length > 40 ? s[..40] + "…" : s) + "\"";
        }

        if (v.IsBoolean)
        {
            return "boolean " + (v.AsBoolean ? "true" : "false");
        }

        if (v.IsBigInt)
        {
            return "bigint " + v.AsBigInt.ToString(NumberFormatInfo.InvariantInfo) + "n";
        }

        if (v.IsSymbol)
        {
            return "a symbol";
        }

        if (v.Ref is JsHostObject h)
        {
            return "a " + h.Target.GetType().Name + " object";
        }

        if (v.Ref is JsObject o)
        {
            if (o.IsCallable)
            {
                return "a function";
            }

            if (o is JsArray arr)
            {
                return "an array of " + arr.Length.ToString(NumberFormatInfo.InvariantInfo) + (arr.Length == 1 ? " item" : " items");
            }

            if (o is JsWindowProxy { Guard: not null })
            {
                return "a window proxy";
            }

            var keys = new List<PropertyKey>();
            o.OwnKeys(keys);
            var names = new List<string>();
            foreach (PropertyKey k in keys)
            {
                if (!k.IsSymbol && o.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable)
                {
                    names.Add(k.ToString());
                }
            }

            if (names.Count == 0)
            {
                return "an empty object";
            }

            return "an object with " + (names.Count == 1 ? "key " : "keys ") + string.Join(", ", names.Take(5)) + (names.Count > 5 ? ", …" : string.Empty);
        }

        return "an unknown value";
    }

    /// <summary>A one-line suggestion for converting <paramref name="actual"/> into what was <paramref name="expected"/>, or null.</summary>
    public static string? HelpFor(string expected, JsValue actual)
    {
        bool wantNumber = expected.StartsWith("a number", StringComparison.Ordinal) || expected.StartsWith("a finite number", StringComparison.Ordinal) || expected.StartsWith("an integer", StringComparison.Ordinal);
        if (wantNumber && actual.IsString)
        {
            return "convert the string first: Number(" + Quote(actual.AsString) + ")";
        }

        if (expected.StartsWith("a string", StringComparison.Ordinal) && (actual.IsNumber || actual.IsBoolean))
        {
            return "convert it first: String(value)";
        }

        if (expected.StartsWith("an array", StringComparison.Ordinal) && actual.Ref is JsObject { IsCallable: false } && actual.Ref is not JsArray)
        {
            return "pass an array, for example [value], or Object.values(obj) for the values of an object";
        }

        if (expected.StartsWith("an integer", StringComparison.Ordinal) && actual.IsNumber)
        {
            return "round it first: Math.round(value)";
        }

        if (expected.StartsWith("a boolean", StringComparison.Ordinal) && !actual.IsNullish)
        {
            return "pass true or false; Boolean(value) converts";
        }

        if (expected.StartsWith("a function", StringComparison.Ordinal))
        {
            return "pass a function, for example (x) => x";
        }

        return null;
    }

    /// <summary>"a Name" or "an Name".</summary>
    public static string An(string noun) => (noun.Length > 0 && "AEIOUaeiou".Contains(noun[0], StringComparison.Ordinal) ? "an " : "a ") + noun;

    private static string Quote(string s) => "\"" + (s.Length > 20 ? s[..20] + "…" : s) + "\"";

    /// <summary>The candidate closest to <paramref name="name"/> by edit distance when it is close enough to be a typo; else null.</summary>
    public static string? Nearest(string name, IReadOnlyList<string> candidates)
    {
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (string c in candidates)
        {
            int d = Distance(name, c);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = c;
            }
        }

        return best is not null && bestDistance <= Math.Max(1, Math.Min(name.Length, best.Length) / 3) ? best : null;
    }

    private static int Distance(string a, string b)
    {
        // Optimal string alignment: an adjacent swap ("opne" for "open") costs one edit, as typos go.
        var older = new int[b.Length + 1];
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                if (i > 1 && j > 1 && char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 2]) && char.ToLowerInvariant(a[i - 2]) == char.ToLowerInvariant(b[j - 1]))
                {
                    cur[j] = Math.Min(cur[j], older[j - 2] + 1);
                }
            }

            (older, prev, cur) = (prev, cur, older);
        }

        return prev[b.Length];
    }

    // ---- script -> .NET -------------------------------------------------------------------------------

    /// <summary>Converts to a boolean; only <c>true</c> and <c>false</c> are accepted.</summary>
    public static bool TryBool(JsValue v, ref JsConv c, out bool result)
    {
        result = v.IsBoolean && v.AsBoolean;
        return v.IsBoolean || c.Fail("a boolean", v);
    }

    /// <summary>Converts to a string; only strings are accepted.</summary>
    public static bool TryString(JsValue v, ref JsConv c, out string result)
    {
        result = v.IsString ? v.AsString : string.Empty;
        return v.IsString || c.Fail("a string", v);
    }

    /// <summary>Converts to a single UTF-16 code unit from a one-character string.</summary>
    public static bool TryChar(JsValue v, ref JsConv c, out char result)
    {
        result = default;
        if (!v.IsString)
        {
            return c.Fail("a one-character string (System.Char)", v);
        }

        string s = v.AsString;
        if (s.Length != 1)
        {
            return c.Fail("a one-character string (System.Char)", v);
        }

        result = s[0];
        return true;
    }

    /// <summary>Converts to a double; only numbers are accepted (NaN and the infinities included).</summary>
    public static bool TryDouble(JsValue v, ref JsConv c, string clr, out double result)
    {
        result = v.IsNumber ? v.AsNumber : 0;
        return v.IsNumber || c.Fail("a number (" + clr + ")", v);
    }

    /// <summary>Converts to a signed integer within <paramref name="min"/>..<paramref name="max"/>; a BigInt is accepted when it fits.</summary>
    public static bool TryInteger(JsValue v, ref JsConv c, long min, long max, string clr, out long result)
    {
        result = 0;
        if (v.IsNumber)
        {
            double d = v.AsNumber;
            if (d == Math.Floor(d) && d >= min && d <= max && Math.Abs(d) <= MaxSafe)
            {
                result = (long)d;
                return true;
            }

            return c.Fail(d == Math.Floor(d) && !double.IsInfinity(d) ? "an integer in the range of " + clr + " (" + min.ToString(NumberFormatInfo.InvariantInfo) + " to " + max.ToString(NumberFormatInfo.InvariantInfo) + ")" : "an integer (" + clr + ")", v);
        }

        if (v.IsBigInt && v.AsBigInt >= min && v.AsBigInt <= max)
        {
            result = (long)v.AsBigInt;
            return true;
        }

        return c.Fail("an integer (" + clr + ")", v);
    }

    /// <summary>Converts to an unsigned integer up to <paramref name="max"/>; a BigInt is accepted when it fits.</summary>
    public static bool TryUnsigned(JsValue v, ref JsConv c, ulong max, string clr, out ulong result)
    {
        result = 0;
        if (v.IsNumber)
        {
            double d = v.AsNumber;
            if (d == Math.Floor(d) && d >= 0 && d <= MaxSafe && d <= max)
            {
                result = (ulong)d;
                return true;
            }

            return c.Fail(d == Math.Floor(d) && !double.IsInfinity(d) ? "a non-negative integer in the range of " + clr + " (0 to " + max.ToString(NumberFormatInfo.InvariantInfo) + ")" : "a non-negative integer (" + clr + ")", v);
        }

        if (v.IsBigInt && v.AsBigInt >= 0 && v.AsBigInt <= max)
        {
            result = (ulong)v.AsBigInt;
            return true;
        }

        return c.Fail("a non-negative integer (" + clr + ")", v);
    }

    /// <summary>Converts to a BigInteger; only BigInts are accepted.</summary>
    public static bool TryBigInt(JsValue v, ref JsConv c, out BigInteger result)
    {
        result = v.IsBigInt ? v.AsBigInt : default;
        return v.IsBigInt || c.Fail("a BigInt (System.Numerics.BigInteger)", v);
    }

    /// <summary>Converts to a decimal from a finite number.</summary>
    public static bool TryDecimal(JsValue v, ref JsConv c, out decimal result)
    {
        result = 0;
        if (!v.IsNumber || double.IsNaN(v.AsNumber) || Math.Abs(v.AsNumber) > 7.9e28)
        {
            return c.Fail("a finite number (System.Decimal)", v);
        }

        result = (decimal)v.AsNumber;
        return true;
    }

    /// <summary>Converts to an enum member: the name (case-insensitive) or the underlying number.</summary>
    public static bool TryEnum(JsValue v, ref JsConv c, string[] names, long[] values, string clr, out long result)
    {
        result = 0;
        if (v.IsString)
        {
            string s = v.AsString;
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], s, StringComparison.OrdinalIgnoreCase))
                {
                    result = values[i];
                    return true;
                }
            }
        }
        else if (v.IsNumber)
        {
            foreach (long val in values)
            {
                if (v.AsNumber == val)
                {
                    result = val;
                    return true;
                }
            }
        }

        string list = string.Join(", ", names.Select(n => "'" + n + "'"));
        if (v.IsString)
        {
            string? near = Nearest(v.AsString, names);
            string expected = "one of " + list + " (" + clr + ")";
            return c.Fail(expected, v, near is null ? null : "did you mean '" + near + "'?");
        }

        return c.Fail("one of " + list + " (" + clr + ")", v);
    }

    /// <summary>Converts a script function to a callable object.</summary>
    public static bool TryFunction(JsValue v, ref JsConv c, out JsObject result)
    {
        if (v.Ref is JsObject { IsCallable: true } f)
        {
            result = f;
            return true;
        }

        result = null!;
        return c.Fail("a function", v);
    }

    /// <summary>Converts to any object.</summary>
    public static bool TryObject(JsValue v, ref JsConv c, out JsObject result)
    {
        if (v.Ref is JsObject o)
        {
            result = o;
            return true;
        }

        result = null!;
        return c.Fail("an object", v);
    }

    /// <summary>Builds the TypeError for a call that matches none of a member's overloads.</summary>
    public static JsException NoOverload(JsRealm realm, string member, ReadOnlySpan<JsValue> args, string[] candidates)
    {
        _ = realm;
        var kinds = new List<string>();
        foreach (JsValue v in args)
        {
            kinds.Add(KindName(v));
        }

        string got = "(" + string.Join(", ", kinds) + ")";
        JsException ex = Errors.Make("TypeError", member + ": no overload accepts " + got);
        var info = new HostErrorInfo { PrimaryLabel = "arguments " + got + " match no overload" };
        foreach (string c in candidates)
        {
            info.Notes.Add("overload: " + c);
        }

        info.HostFrames.Add(new StackFrameInfo(member, new Text.SourceText(string.Empty, member), new Text.Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        return ex;
    }

    private static string KindName(JsValue v)
    {
        if (v.IsUndefined)
        {
            return "undefined";
        }

        if (v.IsNull)
        {
            return "null";
        }

        if (v.IsNumber)
        {
            return "number";
        }

        if (v.IsString)
        {
            return "string";
        }

        if (v.IsBoolean)
        {
            return "boolean";
        }

        if (v.IsBigInt)
        {
            return "bigint";
        }

        if (v.IsSymbol)
        {
            return "symbol";
        }

        return v.Ref is JsArray ? "array" : v.Ref is JsObject { IsCallable: true } ? "function" : "object";
    }

    // A conversion runs script's getters and proxy traps inside a host function, whose handler would turn a fault of the engine
    // into an error script can catch. So each read types one itself.
    private static JsValue Read(JsObject o, PropertyKey key)
    {
        try
        {
            return o.Get(key);
        }
        catch (Exception e) when (Faults.IsUnexpected(e))
        {
            throw Faults.Wrap(e);
        }
    }

    private static List<PropertyKey> Keys(JsObject o)
    {
        try
        {
            var keys = new List<PropertyKey>();
            o.OwnKeys(keys);
            return keys;
        }
        catch (Exception e) when (Faults.IsUnexpected(e))
        {
            throw Faults.Wrap(e);
        }
    }

    private static bool IsEnumerable(JsObject o, PropertyKey key)
    {
        try
        {
            return o.PeekOwnProperty(key, out PropertyDescriptor d) && d.Enumerable;
        }
        catch (Exception e) when (Faults.IsUnexpected(e))
        {
            throw Faults.Wrap(e);
        }
    }

    /// <summary>Converts a script array to a list, converting each element.</summary>
    public static bool TryList<T>(JsValue v, ref JsConv c, JsTryConvert<T> element, string expected, out List<T> result)
    {
        result = [];
        if (v.Ref is not JsArray arr)
        {
            return c.Fail(expected, v);
        }

        uint n = arr.Length;
        result.Capacity = (int)Math.Min(n, 1 << 20);
        for (uint i = 0; i < n; i++)
        {
            JsValue item = Read(arr, i.ToString(NumberFormatInfo.InvariantInfo));
            if (!element(item, ref c, out T? r))
            {
                return c.InIndex((int)i);
            }

            result.Add(r);
        }

        return true;
    }

    /// <summary>Converts a plain script object to a string-keyed dictionary, converting each value.</summary>
    public static bool TryDictionary<T>(JsValue v, ref JsConv c, JsTryConvert<T> element, string expected, out Dictionary<string, T> result)
    {
        result = new Dictionary<string, T>(StringComparer.Ordinal);
        if (v.Ref is not JsObject o || o.IsCallable || o is JsArray)
        {
            return c.Fail(expected, v);
        }

        List<PropertyKey> keys = Keys(o);
        foreach (PropertyKey k in keys)
        {
            if (k.IsSymbol || !IsEnumerable(o, k))
            {
                continue;
            }

            if (!element(Read(o, k), ref c, out T? r))
            {
                return c.InProperty(k.ToString());
            }

            result[k.ToString()] = r;
        }

        return true;
    }

    /// <summary>Reads a property of an object being converted to a .NET value type. Returns false (with the failure recorded) only when the property is required and absent.</summary>
    public static bool TryMember(JsObject o, string name, bool required, string expected, ref JsConv c, out JsValue value)
    {
        value = Read(o, name);
        if (value.IsUndefined && required)
        {
            return c.InProperty(name) | c.Missing(expected);
        }

        return true;
    }

    /// <summary>Checks that an object being converted to a .NET value type has no property outside <paramref name="known"/>.</summary>
    public static bool CheckKnown(JsObject o, IReadOnlyList<string> known, ref JsConv c)
    {
        List<PropertyKey> keys = Keys(o);
        foreach (PropertyKey k in keys)
        {
            if (k.IsSymbol || !IsEnumerable(o, k))
            {
                continue;
            }

            string name = k.ToString();
            bool ok = false;
            foreach (string kn in known)
            {
                if (kn == name)
                {
                    ok = true;
                    break;
                }
            }

            if (!ok)
            {
                return c.Unknown(name, known);
            }
        }

        return true;
    }

    /// <summary>Whether a value can be a .NET value type: a plain object (not an array, function or host object).</summary>
    public static bool IsPlainObject(JsValue v) => v.Ref is JsObject o && !o.IsCallable && o is not JsArray && o is not JsHostObject;

    /// <summary>Converts to the target of a host object.</summary>
    public static bool TryHost<T>(JsValue v, ref JsConv c, string expected, out T result)
    {
        if (v.Ref is JsHostObject h && h.Target is T t)
        {
            result = t;
            return true;
        }

        result = default!;
        return c.Fail(expected, v);
    }

    /// <summary>Reads the <c>this</c> of an instance member. Throws a TypeError when it is not a host object of the right type.</summary>
    public static T This<T>(JsValue thisValue, string member)
    {
        if (thisValue.Ref is JsHostObject h && h.Target is T t)
        {
            return t;
        }

        JsException ex = Errors.Make("TypeError", member + ": called on an incompatible receiver (this is " + Describe(thisValue) + "); expected " + An(typeof(T).Name) + " object");
        var info = new HostErrorInfo { PrimaryLabel = "`this` is " + Describe(thisValue) + " here, expected " + An(typeof(T).Name) + " object" };
        info.Help.Add("call the method on the object, as in obj.method(...), or bind it first: obj.method.bind(obj)");
        info.Notes.Add("host function: " + member);
        info.HostFrames.Add(new StackFrameInfo(member, new Text.SourceText(string.Empty, member), new Text.Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        throw ex;
    }

    // ---- kind tests for overload resolution --------------------------------------------------------

    /// <summary>Whether the value is a number with an integral value.</summary>
    public static bool IsInteger(JsValue v) => v.IsNumber && v.AsNumber == Math.Floor(v.AsNumber) && !double.IsInfinity(v.AsNumber);

    /// <summary>Whether the value is a script array.</summary>
    public static bool IsArrayValue(JsValue v) => v.Ref is JsArray;

    /// <summary>Whether the value is a callable object.</summary>
    public static bool IsFunctionValue(JsValue v) => v.Ref is JsObject { IsCallable: true };

    /// <summary>Whether the value is a host object whose target is a <typeparamref name="T"/>.</summary>
    public static bool IsHost<T>(JsValue v) => v.Ref is JsHostObject h && h.Target is T;

    // ---- .NET -> script -----------------------------------------------------------------------------

    /// <summary>Converts a 64-bit integer: a number when it is exactly representable, else a BigInt.</summary>
    public static JsValue FromInt64(long v) => Math.Abs((double)v) <= MaxSafe ? JsValue.FromNumber(v) : JsValue.FromBigInt(v);

    /// <summary>Converts an unsigned 64-bit integer: a number when it is exactly representable, else a BigInt.</summary>
    public static JsValue FromUInt64(ulong v) => v <= MaxSafe ? JsValue.FromNumber(v) : JsValue.FromBigInt(v);

    /// <summary>Converts a string; null becomes <c>null</c>.</summary>
    public static JsValue FromString(string? s) => s is null ? JsValue.Null : JsValue.FromString(s);

    /// <summary>Converts a sequence to a script array using <paramref name="element"/> for each item.</summary>
    public static JsValue FromSequence<T>(JsRealm realm, IEnumerable<T>? items, Func<JsRealm, T, JsValue> element)
    {
        if (items is null)
        {
            return JsValue.Null;
        }

        var list = new List<JsValue>();
        foreach (T item in items)
        {
            list.Add(element(realm, item));
        }

        return JsValue.FromObject(realm.NewArray(list));
    }

    /// <summary>Converts a string-keyed dictionary to a plain script object (keys in enumeration order).</summary>
    public static JsValue FromDictionary<T>(JsRealm realm, IEnumerable<KeyValuePair<string, T>>? items, Func<JsRealm, T, JsValue> element)
    {
        if (items is null)
        {
            return JsValue.Null;
        }

        JsObject o = realm.NewObject();
        foreach (KeyValuePair<string, T> kv in items)
        {
            realm.DefineData(o, kv.Key, element(realm, kv.Value));
        }

        return JsValue.FromObject(o);
    }

    // ---- calling back into script ---------------------------------------------------------------------

    /// <summary>Calls a script callback from .NET. Must happen on the engine's thread.</summary>
    public static JsValue CallBack(JsRealm realm, JsObject function, params ReadOnlySpan<JsValue> args)
    {
        if (Agent.CurrentOrNull is null)
        {
            throw Faults.Usage(new InvalidOperationException("A script callback was called from a thread that is not running the engine. Call callbacks before the host method returns, or after an await inside an async host method, which resumes on the engine's thread."));
        }

        return realm.Call(JsValue.FromObject(function), default, args);
    }

    // ---- tasks and iterators ----------------------------------------------------------------------------

    /// <summary>Starts a task-returning host method and returns a promise for its result. A synchronous throw rejects the promise.</summary>
    public static JsValue FromTask<T>(JsRealm realm, string member, Func<Task<T>> start, Func<JsRealm, T, JsValue> toJs)
    {
        return Bridge(realm, member, start, (t, p) =>
        {
            T value = ((Task<T>)t).Result;
            p.ResolveRaw(toJs(realm, value));
        });
    }

    /// <summary>Starts a task-returning host method with no result; the promise fulfils with undefined.</summary>
    public static JsValue FromTask(JsRealm realm, string member, Func<Task> start)
    {
        return Bridge(realm, member, start, (_, p) => p.ResolveRaw(default));
    }

    /// <summary>The frames of a host call site without the leading built-in or host function frames: what script was doing when it called.</summary>
    private static List<StackFrameInfo> StitchableFrames(List<StackFrameInfo> callSite)
    {
        int skip = 0;
        while (skip < callSite.Count && (callSite[skip].IsNative || callSite[skip].IsHost))
        {
            skip++;
        }

        return skip == 0 ? callSite : callSite.GetRange(skip, callSite.Count - skip);
    }

    /// <summary>The resource limit a failed host task carries, wherever in the method it was thrown: it ends the run, so it never becomes a rejection script could catch.</summary>
    private static JsLimitException? LimitOf(Task task)
        => task.IsFaulted ? task.Exception!.InnerExceptions.OfType<JsLimitException>().FirstOrDefault() : null;

    private static JsInternalException? FaultOf(Task task)
        => task.IsFaulted ? task.Exception!.InnerExceptions.OfType<JsInternalException>().FirstOrDefault() : null;

    private static JsValue Bridge(JsRealm realm, string member, Func<Task> start, Action<Task, JsPromise> succeed)
    {
        ScriptEngine engine = realm.Engine;
        Recorder? rec = Agent.Current.Recorder;
        long callId = rec?.CurrentCall ?? -1;
        bool second = rec?.TaskStarted == true;
        if (rec is not null)
        {
            rec.TaskStarted = true;
            if (second && rec.DoneTaskCall == callId)
            {
                rec.DoneTaskCall = -1;
            }
        }

        void NoteDone()
        {
            if (rec is not null && !second)
            {
                rec.DoneTaskCall = callId;
            }
        }

        // A host function that runs again in a replay starts its task for real; the log says when it settles.
        bool replayingLive = rec is { Replaying: true };

        // A host function that a replay does not run again: what its task builds for script is charged once, from the settled value
        // (below), as the replay charges what the log carries. The flag is only set while the function body runs, so it is read now.
        bool buildNotRerun = rec is { Replaying: false, HostFnNotRerun: true };

        JsPromise promise = realm.NewPromise();
        (long Budget, long Limits) started = Agent.Current.RunMark;
        List<StackFrameInfo> callSite = Agent.Current.CaptureFrames(10);
        Task task;
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(engine.HostContext);

        // Whether a limit ended the host call that started the task; known once that call is over.
        bool Cut() => rec?.CutCalls?.Contains(callId) == true;

        // A rejection nothing handles is reported to the host, and a replay, which has no promise of a cut call, would report none.
        void NoteRejection(bool inCall)
        {
            if (rec is null || promise.State != JsPromiseState.Rejected)
            {
                return;
            }

            if (inCall)
            {
                // Whether a limit ends this call is not known yet.
                (rec.ExposedTaskCalls ??= []).Add(callId);
            }
            else if (Cut())
            {
                rec.Log.MarkNotReplayable("a task of a host call that a limit ended was rejected");
            }
        }

        // The settlement of a task that is already done when it reaches us happens inside the host call, before the call's own
        // log entry is written. The log must read "call, then settlement", as a replay consumes it, so such entries wait for the call.
        void Log(bool inCall, Action write)
        {
            // A replay knows no task of a call that left no event.
            if (rec is null || replayingLive || rec.StoppedCalls?.Contains(callId) == true || Cut())
            {
                return;
            }

            if (inCall)
            {
                rec.Emit(write);
            }
            else
            {
                write();
            }
        }

        void LogFailure(bool inCall, Exception e)
        {
            if (e is JsException)
            {
                Log(inCall, () => rec!.LogSettlement(callId, promise));
            }
            else
            {
                Log(inCall, () => rec!.WriteDotNet("task", member, e, callId));
            }
        }

        // The host method's continuations carry the frames that called it, so a callback it makes after an await is stitched to this call.
        var stitched = new AsyncStackContext(Agent.Current, StitchableFrames(callSite)) { InSyncCall = true, ForTask = true };
        Agent agent = Agent.Current;
        if (agent.JobContextHook is not null)
        {
            // The continuations of the method, and the settlement of its task, run on behalf of this call.
            stitched.Job = new HostFlow(agent, promise.MadeUnder!.Value, null);
        }
        (long Serial, double Deadline) mark = agent.StopMark;
        AsyncStackScope scope = AsyncStackContext.Enter(stitched);
        try
        {
            task = start();
        }
        catch (Exception e) when (e is not (JsLimitException or JsInternalException or OperationCanceledException))
        {
            promise.RejectRaw(e is JsException je ? je.Value : HostErrors.FromException(e, member, callSite).Value);
            LogFailure(true, e);
            NoteRejection(true);
            NoteDone();
            if (replayingLive)
            {
                // The recording logged the failure as a settlement that follows the call; the replay has nothing left to do for it.
                rec!.LiveTasks[callId] = static () => { };
            }

            return promise.Value;
        }
        finally
        {
            stitched.InSyncCall = false;
            scope.Dispose();
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        // A fault of the engine met inside the method ends the run, before or after an await: script never sees it.
        if (FaultOf(task) is { } earlyFault)
        {
            ExceptionDispatchInfo.Throw(earlyFault);
        }

        // Thrown before the method's first await: it passes through the host call as a limit from a synchronous host function does.
        if (LimitOf(task) is { } early)
        {
            ExceptionDispatchInfo.Throw(early);
        }

        // A budget the method opened for itself running out of time is the method's own affair; every other reason reaches the run.
        bool Ends(StopScope read)
            => read.Cause != StopCause.None
                && (read.Cause != StopCause.WallClock || !read.Own || read.Serial == mark.Serial || read.Deadline == mark.Deadline);

        // Whether a token the task read, before it returned or later, has fired; the task stops being watched.
        bool Done()
        {
            if (agent.Stop is not { } signal)
            {
                return false;
            }

            lock (signal.Gate)
            {
                if (stitched.StopDone)
                {
                    return false;
                }

                signal.TaskDone(stitched);
                return stitched.StopReads?.Exists(Ends) == true;
            }
        }

        if (agent.Stop is { } stopSignal && agent.TokenRead is { } before)
        {
            lock (stopSignal.Gate)
            {
                // The host function read it before it started the task.
                StopSignal.Note(stitched, before);
                if (stitched.StopReads!.Exists(Ends) && agent.FiredStop() is not null)
                {
                    // It fired while the method started: the call ends the run, and nothing of the task is delivered.
                    stopSignal.TaskDone(stitched);
                    return promise.Value;
                }
            }
        }

        // A task that is done already is covered by the look at the token when the host function ends.
        if (replayingLive || task.IsCompleted)
        {
            Done();
        }

        void Settle(bool inCall)
        {
            if (FaultOf(task) is { } fault)
            {
                rec?.Log.MarkNotReplayable("a host task ended with a fault of the engine");
                ExceptionDispatchInfo.Throw(fault);
            }

            // After an await it ends the run that is pumping the task's completion; the promise stays pending.
            if (LimitOf(task) is { } limit)
            {
                // It ends a run once: a limit for a run or budget that is over already is dropped. Nothing is logged, so the
                // promise stays pending in a replay too. The host's request to stop (Terminated) is never dropped: it is about what is
                // running now, and an interrupt has been consumed by being noticed.
                if (limit.Kind != LimitKind.Terminated && agent.IsOver(started))
                {
                    return;
                }

                if (Cut())
                {
                    rec!.Log.MarkNotReplayable("a task of a host call that a limit ended reached a limit of its own");
                }

                Log(inCall, () => rec!.LogLimitSettlement(callId, limit));
                ExceptionDispatchInfo.Throw(limit);
            }

            bool stopped = Done();

            // A stop token ended the run at the call that started the task: nothing of it is delivered, and a replay knows no such task.
            if (rec?.StoppedCalls?.Contains(callId) == true)
            {
                return;
            }

            // The method may have returned early because its token fired: the run it belongs to ends, and the promise stays pending.
            if (stopped)
            {
                if (!agent.IsOver(started) && agent.FiredStop() is { } stop)
                {
                    JsLimitException over = agent.Halt(stop.Cause, stop.LimitMs);
                    Log(inCall, () => rec!.LogLimitSettlement(callId, over));
                    throw over;
                }

                return;
            }

            if (task.IsCompletedSuccessfully)
            {
                if (rec is not null)
                {
                    rec.Suspended++;
                }

                bool previousNotRerun = rec?.HostFnNotRerun ?? false;
                if (rec is not null && buildNotRerun)
                {
                    rec.HostFnNotRerun = true;
                }

                using Agent.JobContextScope context = agent.EnterJobContext(promise.MadeUnder?.Value);
                try
                {
                    succeed(task, promise);
                }
                catch (JsException je)
                {
                    promise.RejectRaw(je.Value);
                }
                finally
                {
                    if (rec is not null)
                    {
                        rec.HostFnNotRerun = previousNotRerun;
                        rec.Suspended--;
                    }
                }

                Log(inCall, () => rec!.LogSettlement(callId, promise));

                // What the host's task produced has entered the engine and the log: charged once the settlement is logged, so that a
                // replay, which reads the settlement and then charges, stops at the same place.
                if (promise.State == JsPromiseState.Fulfilled && !Cut())
                {
                    ValueCodec.Charge(Agent.Current, promise.ResultRaw);
                }
            }
            else
            {
                Exception e = task.Exception is { InnerExceptions.Count: > 0 } agg ? agg.InnerExceptions[0] : new TaskCanceledException(task);
                promise.RejectRaw(e is JsException je ? je.Value : HostErrors.FromException(e, member, callSite).Value);
                LogFailure(inCall, e);
            }

            NoteRejection(inCall);
        }

        if (replayingLive)
        {
            rec!.LiveTasks[callId] = () =>
            {
                engine.AwaitLiveTask(task);
                Settle(false);
            };
        }
        else if (task.IsCompleted)
        {
            NoteDone();
            Settle(true);
        }
        else
        {
            engine.BeginHostOperation();
            _ = task.ContinueWith(_ => engine.Post(() =>
            {
                engine.EndHostOperation();
                Settle(false);
            }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return promise.Value;
    }

    /// <summary>Wraps a sequence as a script iterator (an object with <c>next</c>, <c>return</c> and <c>[Symbol.iterator]</c>); items are produced as the script asks.</summary>
    public static JsValue FromEnumerable<T>(JsRealm realm, string member, IEnumerable<T>? items, Func<JsRealm, T, JsValue> element)
    {
        if (items is null)
        {
            return JsValue.Null;
        }

        IEnumerator<T> e = items.GetEnumerator();
        bool done = false;
        JsObject it = realm.NewObject(realm.Inner.IteratorPrototype);
        realm.DefineData(it, "next", JsValue.FromObject(realm.NewFunction("next", 0, (_, _) =>
        {
            if (!done && e.MoveNext())
            {
                return JsValue.FromObject(Ops.CreateIterResult(element(realm, e.Current), false));
            }

            if (!done)
            {
                done = true;
                e.Dispose();
            }

            return JsValue.FromObject(Ops.CreateIterResult(default, true));
        })), JsAttributes.Method);
        realm.DefineData(it, "return", JsValue.FromObject(realm.NewFunction("return", 0, (_, a) =>
        {
            if (!done)
            {
                done = true;
                e.Dispose();
            }

            return JsValue.FromObject(Ops.CreateIterResult(a.Length > 0 ? a[0] : default, true));
        })), JsAttributes.Method);
        _ = member;
        return JsValue.FromObject(it);
    }

    /// <summary>Wraps an async sequence as a script async iterator whose <c>next()</c> returns promises.</summary>
    public static JsValue FromAsyncEnumerable<T>(JsRealm realm, string member, IAsyncEnumerable<T>? items, Func<JsRealm, T, JsValue> element)
    {
        if (items is null)
        {
            return JsValue.Null;
        }

        IAsyncEnumerator<T> e = items.GetAsyncEnumerator();
        bool done = false;
        JsObject it = realm.NewObject(realm.Inner.AsyncIteratorPrototype);
        realm.DefineData(it, "next", JsValue.FromObject(realm.NewFunction("next", 0, (_, _) =>
            FromTask(realm, member, () => MoveNext(e), (_, moved) =>
            {
                if (moved)
                {
                    return JsValue.FromObject(Ops.CreateIterResult(element(realm, e.Current), false));
                }

                done = true;
                return JsValue.FromObject(Ops.CreateIterResult(default, true));
            }))), JsAttributes.Method);
        realm.DefineData(it, "return", JsValue.FromObject(realm.NewFunction("return", 1, (_, a) =>
        {
            JsValue arg = a.Length > 0 ? a[0] : default;
            if (done)
            {
                return FromTask(realm, member, () => Task.FromResult(0), (_, _) => JsValue.FromObject(Ops.CreateIterResult(arg, true)));
            }

            done = true;
            return FromTask(realm, member, async () =>
            {
                await e.DisposeAsync().ConfigureAwait(false);
                return 0;
            }, (_, _) => JsValue.FromObject(Ops.CreateIterResult(arg, true)));
        })), JsAttributes.Method);
        return JsValue.FromObject(it);
    }

    /// <summary>Turns the value a script callback returned into a task: a promise is followed, anything else completes at once.</summary>
    public static Task AwaitPromise(JsRealm realm, JsValue result)
    {
        JsPromise? p = realm.AsPromise(result);
        if (p is null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        p.OnSettled((state, v) =>
        {
            if (state == JsPromiseState.Fulfilled)
            {
                tcs.TrySetResult();
            }
            else
            {
                tcs.TrySetException(new JsException(v) { Site = p.RejectedAt });
            }
        });
        return tcs.Task;
    }

    /// <summary>Like <see cref="AwaitPromise(JsRealm, JsValue)"/>, converting the fulfilment value with <paramref name="convert"/>.</summary>
    public static Task<T> AwaitPromise<T>(JsRealm realm, JsValue result, JsConv conv, JsTryConvert<T> convert)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Finish(JsValue v)
        {
            if (convert(v, ref conv, out T? r))
            {
                tcs.TrySetResult(r);
            }
            else
            {
                tcs.TrySetException(conv.ToException());
            }
        }

        JsPromise? p = realm.AsPromise(result);
        if (p is null)
        {
            Finish(result);
        }
        else
        {
            p.OnSettled((state, v) =>
            {
                if (state == JsPromiseState.Fulfilled)
                {
                    Finish(v);
                }
                else
                {
                    tcs.TrySetException(new JsException(v) { Site = p.RejectedAt });
                }
            });
        }

        return tcs.Task;
    }

    private static async Task<bool> MoveNext<T>(IAsyncEnumerator<T> e) => await e.MoveNextAsync().ConfigureAwait(false);
}
