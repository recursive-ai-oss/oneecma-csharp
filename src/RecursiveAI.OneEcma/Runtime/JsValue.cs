using System.Numerics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>A Symbol value (ECMA-262 6.1.5.1). Identity is the reference.</summary>
public sealed class JsSymbol
{
    internal JsSymbol(string? description) => Description = description;

    /// <summary>The description, or null when the symbol was created without one.</summary>
    public string? Description { get; }

    /// <summary>The key a global registry (<c>Symbol.for</c>) used, or null.</summary>
    internal string? RegistryKey { get; set; }

    /// <summary>A <see cref="KeyData"/> once the symbol is the key of a <c>WeakMap</c>.</summary>
    internal KeyData? WeakData;

    /// <inheritdoc/>
    public override string ToString() => "Symbol(" + Description + ")";
}

/// <summary>
/// An ECMAScript value: a 16-byte struct holding one reference and 64 bits. A value that needs no object
/// (undefined, null, boolean, number) has a null reference, so storing it costs the garbage collector nothing
/// and arithmetic never allocates. <c>default</c> is <c>undefined</c>, which makes zeroed stacks and slot
/// arrays correct. The other kinds are string (<see cref="string"/> or a lazily flattened <see cref="Rope"/>),
/// symbol, bigint and object.
/// </summary>
public partial struct JsValue : IEquatable<JsValue>
{
    // Layout of the 64 bits when the reference is null:
    //   below 2^32      undefined (0; a traced replay puts the id of the value's origin here)
    //   2^32 + n        null, false, true, the uninitialised marker, an array hole
    //   2^33 and above  a number: the bits of the double XOR NumberKey
    // NumberKey is a quiet NaN with a payload no arithmetic produces, so every double, +0 included, maps to 2^33 or
    // above. The doubles that would not are NaNs that only raw bytes or a host can supply; FromNumber replaces them
    // with the ordinary NaN, so no script can forge another kind of value out of a number. So that arithmetic on a raw
    // double cannot produce one either, it also replaces signalling NaNs (arithmetic quiets them) and the same payloads
    // with the sign bit set (negation clears it): every NaN a number holds stays allowed under both.
    // A value with a reference has bits below 2^32 (0, except where a slot keeps a small integer beside its object),
    // so the number test needs no look at the reference.
    internal const ulong NumberKey = 0x7FFC_0000_0000_0000UL;
    internal const int NumberShift = 33;
    private const ulong QuietNaN = 0x7FF8_0000_0000_0000UL;
    internal const ulong NullBits = (1UL << 32) + 1;
    private const ulong FalseBits = (1UL << 32) + 2;
    internal const ulong TrueBits = (1UL << 32) + 3;
    internal const ulong TdzBits = (1UL << 32) + 4;
    private const ulong HoleBits = (1UL << 32) + 5;
    private const ulong LazyArgumentsBits = (1UL << 32) + 6;

    // Not readonly, because the compiled tier sets them one by one (Jit/Translator.cs, "small operations written in place"), which no code may
    // do to a readonly field. C# code sets them only here in the constructors. Every instance member is marked readonly instead: that
    // is what keeps the compiler from copying a value held in a readonly field or passed with `in` before each use.
    internal object? Ref;
    internal ulong _bits;

    /// <summary>A value that holds an object. <paramref name="payload"/> is a small integer kept beside it (or, with no reference, the origin id of a traced undefined).</summary>
    internal JsValue(object? r, int payload = 0)
    {
        Ref = r;
        _bits = (uint)payload;
    }

    private JsValue(ulong bits) => _bits = bits;

    /// <summary>The number. Only valid when <see cref="IsNumber"/>; callers test that first.</summary>
    internal readonly double Num
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => BitConverter.Int64BitsToDouble((long)(_bits ^ NumberKey));
    }

    /// <summary>The small integer beside a reference, or the origin id of a traced undefined.</summary>
    internal readonly int Payload => (int)_bits;

    /// <summary>The payload as it is kept, for the code the compiled tier writes in place of a constructor (Jit/Translator.cs).</summary>
    internal readonly ulong Bits => _bits;

    // The tests of the members below for a value passed by value, read field by field: a property read makes the JIT copy the
    // parameter first, and a large compiled function runs out of locals for inlining over it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Numeric(JsValue v) => (v._bits >> NumberShift) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double NumberOf(JsValue v) => BitConverter.Int64BitsToDouble((long)(v._bits ^ NumberKey));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Truthy(JsValue v) => v._bits == TrueBits || (v._bits != FalseBits && Ops.ToBoolean(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Nullish(JsValue v) => v.Ref is null && ((v._bits >> 32) == 0 || v._bits == NullBits);

    /// <summary>The number whose payload is <paramref name="bits"/>.</summary>
    internal static double NumberFrom(ulong bits) => BitConverter.Int64BitsToDouble((long)(bits ^ NumberKey));

    /// <summary><see cref="SameSpecial"/> of two values without a reference, of which at most one is a number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool SamePayload(JsValue a, JsValue b) => a._bits == b._bits || ((a._bits | b._bits) >> 32) == 0;

    /// <summary>For two values without a reference: whether each is undefined or null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool BothNullish(JsValue a, JsValue b) => a._bits <= NullBits && b._bits <= NullBits;

    /// <summary>The payload of the number <paramref name="d"/> (<see cref="FromNumber"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong NumberBits(double d) => double.IsNaN(d) ? NaNBits(d) : (ulong)BitConverter.DoubleToInt64Bits(d) ^ NumberKey;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong NaNBits(double d) => FromNumber(d)._bits;

    /// <summary>
    /// <c>to = value</c>, without the garbage collector's write barrier when the value has no reference: the branch lets
    /// the JIT see that what it writes is null.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Copy(ref JsValue to, JsValue value)
    {
        if (value.Ref is null)
        {
            to = new JsValue(value._bits);
        }
        else
        {
            to = value;
        }
    }

    /// <summary>
    /// <see cref="Copy"/> from a slot, read field by field. A slot just written is written 8 bytes at a time, and the processor
    /// stalls when it is read back as one 16-byte value, which the JIT does for a whole struct passed by value.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CopyFields(ref JsValue to, ref readonly JsValue from)
    {
        if (from.Ref is null)
        {
            to = new JsValue(from._bits);
        }
        else
        {
            to = from;
        }
    }

    /// <summary>The longest array <see cref="Wipe(JsValue[])"/> and <see cref="CopyInto"/> go through element by element.</summary>
    private const int ShortArray = 8;

    /// <summary>
    /// <see cref="Array.Clear(Array)"/> for the few slots of a call, where the runtime's helper costs more than the stores do.
    /// Storing undefined needs no write barrier.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Wipe(JsValue[] values) => Wipe(values, values.Length);

    /// <summary>The same for the first <paramref name="count"/> values of an array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Wipe(JsValue[] values, int count)
    {
        if (count > ShortArray)
        {
            // The span's clear is the same one without Array.Clear's looking up what the array holds.
            values.AsSpan(0, count).Clear();
            return;
        }

        for (int i = 0; i < count; i++)
        {
            values[i] = default;
        }
    }

    /// <summary>Copies the arguments of a call to the start of <paramref name="to"/>, which is at least as long; see <see cref="Wipe(JsValue[])"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CopyInto(ReadOnlySpan<JsValue> from, JsValue[] to)
    {
        if (from.Length > ShortArray)
        {
            from.CopyTo(to);
            return;
        }

        for (int i = 0; i < from.Length; i++)
        {
            CopyFields(ref to[i], in from[i]);
        }
    }

    /// <summary>The undefined value.</summary>
    public static JsValue Undefined => default;

    /// <summary>The null value.</summary>
    public static JsValue Null => new(NullBits);

    /// <summary>The value true.</summary>
    public static JsValue True => new(TrueBits);

    /// <summary>The value false.</summary>
    public static JsValue False => new(FalseBits);

    internal static JsValue Tdz => new(TdzBits);

    /// <summary>What the <c>arguments</c> binding holds while the object has not been needed; never visible to script.</summary>
    internal static JsValue LazyArguments => new(LazyArgumentsBits);

    internal readonly bool IsLazyArguments => _bits == LazyArgumentsBits && Ref is null;

    internal static JsValue Hole => new(HoleBits);

    /// <summary>True for undefined.</summary>
    public readonly bool IsUndefined => Ref is null && (_bits >> 32) == 0;

    /// <summary>True for null.</summary>
    public readonly bool IsNull => _bits == NullBits;

    /// <summary>True for undefined or null.</summary>
    public readonly bool IsNullish => Ref is null && ((_bits >> 32) == 0 || _bits == NullBits);

    /// <summary>True for numbers.</summary>
    public readonly bool IsNumber
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_bits >> NumberShift) != 0;
    }

    /// <summary>True for booleans.</summary>
    public readonly bool IsBoolean => _bits - FalseBits <= TrueBits - FalseBits;

    /// <summary>True for strings.</summary>
    public readonly bool IsString => Ref is string or Rope;

    /// <summary>True for symbols.</summary>
    public readonly bool IsSymbol => Ref is JsSymbol;

    /// <summary>True for bigints.</summary>
    public readonly bool IsBigInt => Ref is BigInteger;

    /// <summary>True for objects (including functions).</summary>
    public readonly bool IsObject => Ref is JsObject;

    internal readonly bool IsTdz => _bits == TdzBits;

    internal readonly bool IsHole => _bits == HoleBits;

    internal readonly bool IsTrue => _bits == TrueBits;

    /// <summary>For two values without a reference: whether they are the same undefined, null or boolean.</summary>
    internal readonly bool SameSpecial(JsValue other) => _bits == other._bits || ((_bits | other._bits) >> 32) == 0;

    /// <summary>The object, or null when this is not an object.</summary>
    public readonly JsObject? AsObject => Ref as JsObject;

    /// <summary>The number value. Only meaningful when <see cref="IsNumber"/>.</summary>
    public readonly double AsNumber => IsNumber ? Num : 0;

    /// <summary>Creates a number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue FromNumber(double d)
    {
        ulong raw = (ulong)BitConverter.DoubleToInt64Bits(d);
        if (double.IsNaN(d))
        {
            ulong magnitude = raw & long.MaxValue;
            if (magnitude < QuietNaN || ((magnitude ^ NumberKey) >> NumberShift) == 0)
            {
                raw = (ulong)BitConverter.DoubleToInt64Bits(double.NaN);
            }
        }

        return new(raw ^ NumberKey);
    }

    /// <summary>Creates a boolean.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue FromBoolean(bool b) => new(b ? TrueBits : FalseBits);

    /// <summary>Creates a string value.</summary>
    public static JsValue FromString(string s) => new(s, 0);

    /// <summary>Creates a bigint value.</summary>
    public static JsValue FromBigInt(BigInteger b) => new(b, 0);

    /// <summary>Wraps an object.</summary>
    public static JsValue FromObject(JsObject o) => new(o, 0);

    /// <summary>Wraps a symbol (create one with <see cref="JsRealm.NewSymbol"/>).</summary>
    public static JsValue FromSymbol(JsSymbol s) => new(s, 0);

    internal static JsValue FromRope(Rope r) => new(r, 0);

    /// <summary>The string content. Only meaningful when <see cref="IsString"/>; any other value throws <see cref="InvalidCastException"/>.</summary>
    public readonly string AsString => Ref as string ?? ((Rope)(Ref ?? throw new InvalidCastException("The value is not a string."))).Flatten();

    /// <summary>The ECMAScript <c>typeof</c> result.</summary>
    public readonly string TypeOf => Ref switch
    {
        string or Rope => "string",
        JsObject o => o.TypeOfName,
        JsSymbol => "symbol",
        BigInteger => "bigint",
        null => IsNumber ? "number" : IsNull ? "object" : IsBoolean ? "boolean" : "undefined",
        _ => "undefined",
    };

    /// <summary>A debugging rendering; for the language-level conversion use the abstract operations.</summary>
    public override readonly string ToString() => Ops.DebugString(this);

    /// <inheritdoc/>
    public readonly bool Equals(JsValue other) => Ops.SameValue(this, other);

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is JsValue v && Equals(v);

    /// <inheritdoc/>
    public override readonly int GetHashCode() => Ref switch
    {
        null => IsNumber ? Num.GetHashCode() : IsUndefined ? 0 : (int)_bits,
        string s => s.GetHashCode(StringComparison.Ordinal),
        // Equal strings are equal values however they are held, so the characters are hashed.
        Rope r => r.Flatten().GetHashCode(StringComparison.Ordinal),
        _ => Ref.GetHashCode(),
    };

    /// <summary>SameValue.</summary>
    public static bool operator ==(JsValue a, JsValue b) => a.Equals(b);

    /// <summary>Negated SameValue.</summary>
    public static bool operator !=(JsValue a, JsValue b) => !a.Equals(b);
}

/// <summary>
/// A string whose characters are not in one <see cref="string"/> yet: a lazily flattened concatenation, so <c>s = s + x</c> in a
/// loop is linear instead of quadratic, or a part of a longer string (<see cref="SliceRope"/>).
/// </summary>
internal class Rope
{
    private object _left;
    private object? _right;
    private string? _flat;

    // A copy a host has read. It is paid for, but script does not see it: what script is charged must not depend on a host's reads,
    // which a replay does not make.
    private string? _hostCopy;

    // Single characters read so far without flattening, and whether the script has already been charged for the flat string.
    private byte _reads;
    private bool _charged;

    internal Rope(object left, object right, int length)
    {
        _left = left;
        _right = right;
        Length = length;
    }

    /// <summary>A rope with no right side: the part of <paramref name="source"/> a <see cref="SliceRope"/> stands for.</summary>
    private protected Rope(string source, int length)
    {
        _left = source;
        Length = length;
    }

    /// <summary>The characters of <paramref name="node"/> (a string or a rope) when it has them without joining two sides.</summary>
    private static bool TryLeaf(object node, out ReadOnlySpan<char> text)
    {
        if (node is string s)
        {
            text = s;
            return true;
        }

        var r = (Rope)node;
        if (r._flat is not null)
        {
            text = r._flat;
            return true;
        }

        if (r._right is null)
        {
            text = ((string)r._left).AsSpan(((SliceRope)r).Start, r.Length);
            return true;
        }

        text = default;
        return false;
    }

    internal int Length { get; }

    /// <summary>The left side; for a <see cref="SliceRope"/> that has no flat string yet, its source.</summary>
    private protected object Left => _left;

    // A part that slicing a string made (SliceRope.BaseLength). Its characters are billed when the script first needs them in one string,
    // not for reading them where they lie: a scanner that reads and slices a long string does not pay for what it never copies.
    private bool IsSharedPart => this is SliceRope { BaseLength: > 0 };

    /// <summary>The characters when they are in one string already, else null: <see cref="Flatten"/> would charge.</summary>
    internal string? Flat => _flat;

    /// <summary>The first <paramref name="max"/> characters (all of them when the rope is shorter), read without flattening. Diagnostics use it so that showing a value never changes what the script is charged for or when its ropes flatten.</summary>
    internal string Head(int max)
    {
        if (_flat is not null)
        {
            return _flat.Length <= max ? _flat : _flat[..max];
        }

        var sb = new System.Text.StringBuilder();
        Stack<object>? pending = null;
        object cur = this;
        while (sb.Length < max)
        {
            if (TryLeaf(cur, out ReadOnlySpan<char> leaf))
            {
                sb.Append(leaf[..Math.Min(leaf.Length, max - sb.Length)]);
            }
            else
            {
                var r = (Rope)cur;
                (pending ??= new Stack<object>()).Push(r._right!);
                cur = r._left;
                continue;
            }

            if (pending is null || pending.Count == 0)
            {
                break;
            }

            cur = pending.Pop();
        }

        return sb.ToString();
    }

    /// <summary>
    /// The character at <paramref name="index"/>, which must be in range. A script that reads a character between two appends would
    /// flatten a new string every time, so the first few reads of a long rope walk it instead. The script is charged as if the rope
    /// had been flattened at the first read, so limits are reached at the same point either way.
    /// </summary>
    internal char CharAt(int index)
    {
        const int ShortestWalked = 1024, MostReads = 4, DeepestWalk = 32;
        if (_flat is not null)
        {
            return _flat[index];
        }

        // A shared part of a string is read where it lies: no copy, and nothing to charge for one.
        if (IsSharedPart)
        {
            return ((string)_left).AsSpan(((SliceRope)this).Start, Length)[index];
        }

        if (Length < ShortestWalked || _reads == MostReads || Agent.CurrentOrNull is not { Diagnosing: false, ReadsForHost: false } agent)
        {
            return Flatten()[index];
        }

        if (!_charged)
        {
            agent.Alloc((long)Length * 2);
            _charged = true;
        }

        _reads++;
        object cur = this;
        int offset = index;
        for (int steps = 0; steps < DeepestWalk; steps++)
        {
            if (TryLeaf(cur, out ReadOnlySpan<char> leaf))
            {
                return leaf[offset];
            }

            var r = (Rope)cur;
            int left = r._left is string s ? s.Length : ((Rope)r._left).Length;
            if (offset < left)
            {
                cur = r._left;
            }
            else
            {
                offset -= left;
                cur = r._right!;
            }
        }

        return Flatten()[index];
    }

    /// <summary>
    /// Charges the script for the flat string, once, without making it: for an operation that used to flatten and needs no character,
    /// so that a limit is reached where it was. Free while diagnostics run, as flattening is.
    /// </summary>
    internal void Bill()
    {
        if (_flat is null && !_charged && !IsSharedPart && Agent.CurrentOrNull is { Diagnosing: false, ReadsForHost: false } agent)
        {
            agent.Alloc((long)Length * 2);
            _charged = true;
        }
    }

    /// <summary>
    /// The characters in one string, charged to the script the first time it needs them; the rope then keeps the string.
    /// <para>
    /// A host function's read is charged once, as a charge of the host's own, and the copy kept for its next read; the script's own
    /// charge is not moved by it. A read nothing can be charged for (a report being built, a call with no engine running) copies the
    /// characters and keeps nothing: a kept copy would be memory no limit has seen.
    /// </para>
    /// </summary>
    internal string Flatten()
    {
        if (_flat is not null)
        {
            return _flat;
        }

        Agent? agent = Agent.CurrentOrNull;
        if (agent is null or { Diagnosing: true })
        {
            return Peek();
        }

        if (agent.ReadsForHost)
        {
            return ReadForHost(agent);
        }

        if (!_charged)
        {
            agent.Alloc(2L * Length);
            _charged = true;
        }

        string result = _hostCopy ?? Join();
        _hostCopy = null;
        return Keep(result);
    }

    /// <summary>The characters, with nothing charged and nothing changed.</summary>
    internal string Peek() => _flat ?? _hostCopy ?? Join();

    /// <summary>What making the characters flat would still charge the script.</summary>
    internal long Unbilled => _charged ? 0 : 2L * Length;

    private string ReadForHost(Agent agent)
    {
        if (_hostCopy is not null)
        {
            return _hostCopy;
        }

        // A string the script has paid for needs no second charge to be kept.
        if (!_charged && !agent.Recorder!.Engine!.ChargeHostRead(2L * Length))
        {
            return Join();
        }

        return _hostCopy = Join();
    }

    private string Keep(string result)
    {
        _flat = result;
        _left = result;
        _right = null;
        return result;
    }

    private string Join()
    {
        string result = string.Create(Length, this, static (span, root) =>
        {
            // Fills from the end. Ropes built by a loop lean to the left, so following the left spine needs no stack at all;
            // a stack of pending left children is only created when a right child is itself a rope.
            Stack<object>? pending = null;
            int pos = span.Length;
            object cur = root;
            while (true)
            {
                if (TryLeaf(cur, out ReadOnlySpan<char> leaf))
                {
                    pos -= leaf.Length;
                    leaf.CopyTo(span[pos..]);
                    if (pending is null || pending.Count == 0)
                    {
                        return;
                    }

                    cur = pending.Pop();
                    continue;
                }

                var r = (Rope)cur;
                if (r._right is string rs)
                {
                    pos -= rs.Length;
                    rs.CopyTo(span[pos..]);
                    cur = r._left;
                }
                else
                {
                    (pending ??= new Stack<object>()).Push(r._left);
                    cur = r._right!;
                }
            }
        });
        return result;
    }
}

/// <summary>
/// Part of a longer string whose characters are copied only when something needs them. It keeps the whole source alive until then.
/// It is never shorter than a concatenation's rope (<see cref="Shortest"/>), so <see cref="Ops.Concat(Agent, JsValue, JsValue)"/>
/// meets no rope below that length.
/// <para>
/// Two kinds, told apart by <see cref="BaseLength"/>. A primitive's source text (0) has a source that was charged in full, and its copy
/// is charged like any rope's flat string: one source can give any number of these. A long part that <c>slice</c> and its relatives
/// make (positive) is charged for its node, and for its characters only if they are ever copied out; it is only shared when it is at least half of <see cref="BaseLength"/>, so what it keeps
/// alive is at most twice its own size.
/// </para>
/// </summary>
internal sealed class SliceRope(string source, int start, int length, int baseLength = 0) : Rope(source, length)
{
    internal const int Shortest = 24;

    /// <summary>The shortest part worth sharing: below this a copy costs little.</summary>
    internal const int ShortestShared = 1024;

    /// <summary>What a shared part is charged: the size of the node.</summary>
    internal const int SharedBytes = 64;

    internal int Start { get; } = start;

    /// <summary>
    /// For a shared part, a length no smaller than its source's, else 0. It is handed on to parts of this part, so that what is shared, and
    /// so what is billed, is the same whether or not this one has been copied out meanwhile.
    /// </summary>
    internal int BaseLength { get; } = baseLength;

    /// <summary>The string that holds the characters now, and where in it they begin.</summary>
    internal (string Source, int Start) Where => Flat is { } flat ? (flat, 0) : ((string)Left, Start);
}

/// <summary>A property key: a string or a symbol (ECMA-262 6.1.7).</summary>
internal readonly struct PropertyKey : IEquatable<PropertyKey>
{
    internal readonly object Ref;

    internal PropertyKey(string s) => Ref = s;

    internal PropertyKey(JsSymbol s) => Ref = s;

    internal bool IsSymbol => Ref is JsSymbol;

    internal string? String => Ref as string;

    internal JsSymbol? Symbol => Ref as JsSymbol;

    public static implicit operator PropertyKey(string s) => new(s);

    // Every walk of a shape compares keys, mostly ones that differ, and mostly in length: that is told here, without a call.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(PropertyKey other) => ReferenceEquals(Ref, other.Ref) || (Ref is string a && other.Ref is string b && a.Length == b.Length && a == b);

    public override bool Equals(object? obj) => obj is PropertyKey k && Equals(k);

    public override int GetHashCode() => Ref is string s ? s.GetHashCode(StringComparison.Ordinal) : RuntimeHelpers.GetHashCode(Ref);

    internal JsValue ToValue() => Ref is string s ? JsValue.FromString(s) : JsValue.FromSymbol((JsSymbol)Ref);

    /// <summary>The array index (ECMA-262 6.1.7) this key denotes, if any.</summary>
    internal bool TryGetIndex(out uint index)
    {
        if (Ref is string s)
        {
            return TryParseIndex(s, out index);
        }

        index = 0;
        return false;
    }

    internal static bool TryParseIndex(string s, out uint index)
    {
        index = 0;
        int n = s.Length;
        if (n == 0 || n > 10 || s[0] > '9' || s[0] < '0' || (s[0] == '0' && n > 1))
        {
            return false;
        }

        ulong v = 0;
        for (int i = 0; i < n; i++)
        {
            char c = s[i];
            if (c < '0' || c > '9')
            {
                return false;
            }

            v = (v * 10) + (ulong)(c - '0');
        }

        if (v >= uint.MaxValue)
        {
            return false;
        }

        index = (uint)v;
        return true;
    }

    public override string ToString() => Ref is string s ? s : Ref.ToString()!;
}

internal sealed class PropertyKeyComparer : IEqualityComparer<PropertyKey>
{
    internal static readonly PropertyKeyComparer Instance = new();

    public bool Equals(PropertyKey x, PropertyKey y) => x.Equals(y);

    public int GetHashCode(PropertyKey k) => k.GetHashCode();
}
