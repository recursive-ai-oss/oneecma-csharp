using System.Diagnostics;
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
//
// Nothing recorded keeps what it names alive: a site is as old as its code, and what it met may belong to a realm or a prototype
// that the program has dropped since. Shapes and callees are held weakly. One that is gone is no longer told, and nothing is lost
// by that, as no value can have it again.

/// <summary>The functions a call or <c>new</c> site has gone to.</summary>
internal sealed class CallSite
{
    internal const int MaxTargets = 4;

    // In the object itself: a call site is one allocation, however little is ever seen there.
    private Targets _targets;

    [InlineArray(MaxTargets)]
    private struct Targets
    {
        private Target _first;
    }

    private struct Target
    {
        internal WeakReference<object>? Callee;
        internal int Count;
    }

    /// <summary>
    /// Entry <paramref name="i"/>, filled from the start: a script function by its <see cref="FunctionCode"/>, a built-in or host
    /// function as itself. False past the last entry; <paramref name="callee"/> is null for one that is gone.
    /// </summary>
    internal bool Callee(int i, out object? callee)
    {
        callee = null;
        WeakReference<object>? held = _targets[i].Callee;
        held?.TryGetTarget(out callee);
        return held is not null;
    }

    internal int Count(int i) => _targets[i].Count;

    /// <summary>
    /// What the bound functions called at this site lead to (10.4.1), so long as that was one function only, as for
    /// <see cref="Forwarded"/>. Bound functions are not among the callees: a guard on one of those does not cover them.
    /// </summary>
    private object? _bound;
    internal int BoundCount;

    /// <summary>The one function, <see cref="Several"/>, or null when there was none or it is gone.</summary>
    internal object? Bound => Named(_bound);

    internal void SawBound(object underlying) => SawOne(ref _bound, ref BoundCount, underlying);

    private static object? Named(object? held) =>
        held is WeakReference<object> weak ? weak.TryGetTarget(out object? callee) ? callee : null : held;

    // Holds the weak reference to the one function seen, or Several.
    private static void SawOne(ref object? held, ref int count, object callee)
    {
        object seen = ReferenceEquals(callee, Several) ? Several : Weakly(callee);
        if (held is null || ReferenceEquals(held, seen))
        {
            held = seen;
            count++;
        }
        else
        {
            held = Several;
        }
    }

    // One per callee, kept by the callee, so that two entries for one callee are one reference.
    private static WeakReference<object> Weakly(object callee) =>
        callee is FunctionCode code ? code.Weak ??= new(code) : ((NativeFunction)callee).Weak ??= new(callee);

    /// <summary>More than <see cref="MaxTargets"/> callees were seen; none is kept.</summary>
    internal bool Megamorphic;

    /// <summary>
    /// What <c>call</c> or <c>apply</c> at this site ran, so long as it was one function only: its <see cref="FunctionCode"/> or the
    /// built-in; <see cref="Several"/> once there was more than one, and null when there was none or it is gone.
    /// </summary>
    internal object? Forwarded => Named(_forwarded);

    private object? _forwarded;
    internal int ForwardedCount;

    internal static readonly object Several = new();

    internal void SawForwarded(object callee) => SawOne(ref _forwarded, ref ForwardedCount, callee);

    internal void Saw(object callee)
    {
        if (Megamorphic)
        {
            return;
        }

        WeakReference<object> seen = Weakly(callee);
        for (int i = 0; i < MaxTargets; i++)
        {
            ref Target target = ref _targets[i];
            if (ReferenceEquals(target.Callee, seen))
            {
                target.Count++;
                return;
            }

            if (target.Callee is null)
            {
                target.Callee = seen;
                target.Count = 1;
                return;
            }
        }

        Megamorphic = true;
        _targets = default;
    }
}

/// <summary>The receiver shapes a named property site's cache has been filled with; the cache itself keeps only the newest as an object.</summary>
internal sealed class SeenProperties
{
    internal const int MaxShapes = 4;

    private readonly Entry[] _entries = new Entry[MaxShapes];
    private int _count;

    /// <summary>More than <see cref="MaxShapes"/> receiver shapes were seen.</summary>
    internal bool Megamorphic;

    // The holder of an inherited property is the prototype of the receiver's shape, so it is not kept; its shape is named by number.
    private struct Entry
    {
        internal WeakReference<Shape> Receiver;
        internal long HolderShapeId;
        internal int Slot;
    }

    internal void Saw(Shape receiver, int slot, JsObject? holder, Shape? holderShape)
    {
        Debug.Assert(holder is null || ReferenceEquals(holder, receiver.Proto));
        WeakReference<Shape> seen = receiver.Weak ??= new(receiver);
        var entry = new Entry { Receiver = seen, HolderShapeId = holder is null ? 0 : holderShape!.Id, Slot = slot };
        for (int i = 0; i < _count; i++)
        {
            if (ReferenceEquals(_entries[i].Receiver, seen))
            {
                _entries[i] = entry;
                return;
            }
        }

        if (_count < MaxShapes)
        {
            _entries[_count++] = entry;
        }
        else
        {
            Megamorphic = true;
        }
    }

    /// <summary>The entries whose receiver shape is still there, and whose holder, if any, is as it was.</summary>
    internal SeenProperty[] Read()
    {
        var found = new List<SeenProperty>(_count);
        for (int i = 0; i < _count; i++)
        {
            Entry e = _entries[i];
            if (!e.Receiver.TryGetTarget(out Shape? receiver))
            {
                continue;
            }

            if (e.HolderShapeId == 0)
            {
                found.Add(new SeenProperty(receiver, e.Slot, null, null));
            }
            else if (receiver.Proto is { } holder && holder.Shape.Id == e.HolderShapeId)
            {
                found.Add(new SeenProperty(receiver, e.Slot, holder, holder.Shape));
            }
        }

        return [.. found];
    }
}

internal sealed partial class FunctionCode
{
    /// <summary>How feedback names this code (<see cref="CallSite"/>).</summary>
    internal WeakReference<object>? Weak;

    // By position, each made when first needed. The low half of Types is the left operand or the object, the high half the
    // right operand or the key.
    private uint[]? _types;
    private CallSite?[]? _calls;

    /// <summary>
    /// Its compiled calls need not be noted any more: enough have been, or the optimizing tier has looked at this code and left it as
    /// it is. Compiled code reads this before it makes a note.
    /// </summary>
    internal bool CallsSettled;

    // Notes of calls, over all sites of the function, after which it makes no more: the callees are known by then, and one that shows up
    // later only fails a guard, once. Without a bound every call in a function never optimized pays for its note.
    private const int CallNotes = 512;

    private int _callNotesLeft = CallNotes;

    // Notes of operand types that told nothing new, after which no more are made, for the same reason. A note that adds a type is free,
    // so a site that keeps changing is still followed.
    private const int StaleTypeNotes = 1024;

    private int _staleTypeNotesLeft = StaleTypeNotes;

    /// <summary>Records anew, with full allowances: what was guessed from what was seen did not hold.</summary>
    internal void NoteAgain()
    {
        _callNotesLeft = CallNotes;
        _staleTypeNotesLeft = StaleTypeNotes;
        CallsSettled = false;
        NotesTypes = Recorded;
    }

    /// <summary>Nothing more is to be made of this code, so there is nothing to record for.</summary>
    internal void StopNoting()
    {
        _staleTypeNotesLeft = 0;
        NotesTypes = false;
        CallsSettled = true;
    }

    /// <summary>
    /// Its engine has the optimizing tier on, so it is recorded for: its compiled code is made to note what it sees. Part of the key of
    /// compiled code.
    /// </summary>
    internal bool Recorded;

    /// <summary>
    /// Its compiled call sites note their callees too. Only for an engine that builds calls into their callers, which is what those
    /// notes are mostly for: a test in every call site costs more than the rest of the recording together. What the interpreter saw
    /// there is noted in any case. Part of the key of compiled code.
    /// </summary>
    internal bool NotesCalls;

    /// <summary>
    /// Compiled code's slow paths are still to note operand types: <see cref="Recorded"/> and not all allowance used.
    /// </summary>
    internal bool NotesTypes;

    internal void SetNotes(Jit.Opt.OptSettings? opt)
    {
        Recorded = opt is not null && opt.Wants(this);
        NotesCalls = Recorded && opt!.MaxInlineDepth > 0;
        NotesTypes = Recorded && _staleTypeNotesLeft > 0;
    }

    /// <summary>
    /// Compiled code gets a forced way out before every instruction (<see cref="Agent.TakeDeopt"/>), for tests: its engine asked for
    /// that. Part of the key of compiled code, so engines that did not ask are not given it.
    /// </summary>
    internal bool DeoptChecks;

    /// <summary>
    /// Whether the interpreter is to record for this code. Not for its first calls: most code is never run often, and what has been
    /// called a handful of times says little about what it will see.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Records(Agent ag) => ag.Opt is { } opt && Heat >= opt.RecordAfter && opt.Wants(this);

    private sbyte _hasLoop;

    /// <summary>Whether some instruction jumps back.</summary>
    internal bool HasLoop
    {
        get
        {
            if (_hasLoop == 0)
            {
                _hasLoop = -1;
                foreach (Instr instr in Ops)
                {
                    if (instr.Op == Op.JmpBack)
                    {
                        _hasLoop = 1;
                        break;
                    }
                }
            }

            return _hasLoop > 0;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawTypes(int pc, in JsValue left, in JsValue right)
    {
        if (_staleTypeNotesLeft <= 0)
        {
            return;
        }

        ref uint seen = ref (_types ??= new uint[Ops.Length])[pc];
        uint now = seen | (uint)TypeOf(left) | ((uint)TypeOf(right) << 16);
        if (now == seen)
        {
            if (--_staleTypeNotesLeft == 0)
            {
                NotesTypes = false;
            }
        }
        else
        {
            seen = now;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawCall(int pc, object callee)
    {
        if (!CallsSettled)
        {
            SiteOfCall(pc).Saw(callee);
        }
    }

    /// <summary>A call of a built-in, with its receiver: for <c>call</c> and <c>apply</c> that is the function about to run.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawCall(int pc, NativeFunction callee, object? receiver)
    {
        if (CallsSettled)
        {
            return;
        }

        CallSite site = SiteOfCall(pc);
        site.Saw(callee);
        if (callee.Known == KnownBuiltin.FunctionCall || ReferenceEquals(callee.Fn, Builtins.FunctionApply))
        {
            // A receiver that is no script or built-in function (a bound function, a proxy) counts as one more kind of target.
            site.SawForwarded(receiver is ScriptFunction script ? script.Code : receiver as NativeFunction ?? CallSite.Several);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawBoundCall(int pc, BoundFunction callee)
    {
        if (!CallsSettled)
        {
            JsObject underlying = callee.Underlying;
            SiteOfCall(pc).SawBound(underlying is ScriptFunction script ? script.Code : underlying as NativeFunction ?? CallSite.Several);
        }
    }

    // Takes one note from the allowance.
    private CallSite SiteOfCall(int pc)
    {
        if (--_callNotesLeft <= 0)
        {
            CallsSettled = true;
        }

        return (_calls ??= new CallSite?[Ops.Length])[pc] ??= new CallSite();
    }

    /// <summary>Drops what was recorded: callees may belong to a realm that is being released.</summary>
    internal void ForgetFeedback()
    {
        _types = null;
        _calls = null;
        NoteAgain();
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
