using System.Numerics;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma;

// What the interpreter and compiled code have seen at a site, gathered only for an engine whose optimizing tier is on
// (Agent.Opt): callers ask that before they record, and nothing is allocated otherwise. It is invisible to script: nothing
// is charged, logged or thrown. Code that relies on it guards it, so a missing or stale entry costs speed, never correctness.
//
// - Operators and element accesses record only what leaves their fast path, so the fast path costs nothing: a site with
//   nothing recorded has seen numbers (a dense array and a number key), or has not run.
// - Calls record the callee: in the interpreter, and at every compiled call site until the tier gives the function up.
// - Named properties record the shapes that the inline cache is filled with, and nothing it would not hold.

/// <summary>The functions a call or <c>new</c> site has gone to.</summary>
internal sealed class CallSite
{
    internal const int MaxTargets = 4;

    /// <summary>A script function by its <see cref="FunctionCode"/>, a built-in or host function as itself; filled from the start.</summary>
    internal readonly object?[] Callees = new object?[MaxTargets];
    internal readonly int[] Counts = new int[MaxTargets];

    /// <summary>More than <see cref="MaxTargets"/> callees were seen; none is kept.</summary>
    internal bool Megamorphic;

    /// <summary>
    /// What <c>call</c> or <c>apply</c> at this site ran, so long as it was one function only: its <see cref="FunctionCode"/> or the
    /// built-in; <see cref="Several"/> once there was more than one.
    /// </summary>
    internal object? Forwarded;
    internal int ForwardedCount;

    internal static readonly object Several = new();

    internal void SawForwarded(object callee)
    {
        if (Forwarded is null || ReferenceEquals(Forwarded, callee))
        {
            Forwarded = callee;
            ForwardedCount++;
        }
        else
        {
            Forwarded = Several;
        }
    }

    internal void Saw(object callee)
    {
        if (Megamorphic)
        {
            return;
        }

        for (int i = 0; i < MaxTargets; i++)
        {
            if (ReferenceEquals(Callees[i], callee))
            {
                Counts[i]++;
                return;
            }

            if (Callees[i] is null)
            {
                Callees[i] = callee;
                Counts[i] = 1;
                return;
            }
        }

        Megamorphic = true;
        Array.Clear(Callees);
    }
}

/// <summary>The receiver shapes a named property site's cache has been filled with; the cache itself keeps only the newest as an object.</summary>
internal sealed class SeenProperties
{
    internal const int MaxShapes = 4;

    internal readonly SeenProperty[] Entries = new SeenProperty[MaxShapes];
    internal int Count;

    /// <summary>More than <see cref="MaxShapes"/> receiver shapes were seen.</summary>
    internal bool Megamorphic;

    internal void Saw(in SeenProperty property)
    {
        for (int i = 0; i < Count; i++)
        {
            if (ReferenceEquals(Entries[i].Receiver, property.Receiver))
            {
                Entries[i] = property;
                return;
            }
        }

        if (Count < MaxShapes)
        {
            Entries[Count++] = property;
        }
        else
        {
            Megamorphic = true;
        }
    }
}

internal sealed partial class FunctionCode
{
    // By position, each made when first needed. The low half of Types is the left operand or the object, the high half the
    // right operand or the key.
    private uint[]? _types;
    private CallSite?[]? _calls;

    /// <summary>
    /// Its compiled calls need not be noted any more: enough have been, or the optimizing tier has looked at this code and left it as
    /// it is. Compiled code reads this before it makes a note.
    /// </summary>
    internal bool CallsSettled;

    // Notes from compiled code, over all sites of the function, after which it stops making them: the callees are known by then, and
    // one that shows up later only fails a guard, once. Without a bound every call in a function never optimized pays for its note.
    private const int CallNotes = 512;

    internal int CallNotesLeft = CallNotes;

    /// <summary>Has compiled code note callees again, from a full allowance.</summary>
    internal void NoteCallsAgain()
    {
        CallNotesLeft = CallNotes;
        CallsSettled = false;
    }

    /// <summary>Its engine has the optimizing tier on, so its compiled forms have call sites that note their callees.</summary>
    internal bool NotesCalls;

    /// <summary>
    /// Compiled code gets a forced way out before every instruction (<see cref="Agent.TakeDeopt"/>), for tests: its engine asked for
    /// that. Part of the key of compiled code, so engines that did not ask are not given it.
    /// </summary>
    internal bool DeoptChecks;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawTypes(int pc, in JsValue left, in JsValue right) =>
        (_types ??= new uint[Ops.Length])[pc] |= (uint)TypeOf(left) | ((uint)TypeOf(right) << 16);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawCall(int pc, object callee) => ((_calls ??= new CallSite?[Ops.Length])[pc] ??= new CallSite()).Saw(callee);

    /// <summary>A call of a built-in, with its receiver: for <c>call</c> and <c>apply</c> that is the function about to run.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawCall(int pc, NativeFunction callee, object? receiver)
    {
        CallSite site = (_calls ??= new CallSite?[Ops.Length])[pc] ??= new CallSite();
        site.Saw(callee);
        if (callee.Known == KnownBuiltin.FunctionCall || ReferenceEquals(callee.Fn, Builtins.FunctionApply))
        {
            // A receiver that is no script or built-in function (a bound function, a proxy) counts as one more kind of target.
            site.SawForwarded(receiver is ScriptFunction script ? script.Code : receiver as NativeFunction ?? CallSite.Several);
        }
    }

    /// <summary>Drops what was recorded: callees may belong to a realm that is being released.</summary>
    internal void ForgetFeedback()
    {
        _types = null;
        _calls = null;
        NoteCallsAgain();
    }

    internal TypeSet LeftTypes(int pc) => _types is { } t ? (TypeSet)(ushort)t[pc] : TypeSet.None;

    internal TypeSet RightTypes(int pc) => _types is { } t ? (TypeSet)(t[pc] >> 16) : TypeSet.None;

    internal CallSite? CallsAt(int pc) => _calls?[pc];

    private static TypeSet TypeOf(in JsValue v) =>
        v.IsNumber ? TypeSet.Number
        : v.Ref switch
        {
            string or Rope => TypeSet.String,
            JsArray => TypeSet.Array,
            JsObject o => o.IsCallable ? TypeSet.Function : TypeSet.Object,
            JsSymbol => TypeSet.Symbol,
            BigInteger => TypeSet.BigInt,
            _ => v.IsUndefined ? TypeSet.Undefined : v.IsNull ? TypeSet.Null : TypeSet.Boolean,
        };
}
