using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

// The host's .NET functions must find stack to run on, however deeply script has recursed. So every place where script recursion takes
// more of the host stack (compiled calls, built-ins and accessors calling back into script, nested walks) first asks that the reserve
// is still free below where it is, and whatever .NET code script reaches from there starts with that much, however it got there.
//
// The runtime only says whether a small fixed amount is left, but stack that was there once stays there for as long as its thread
// lives. So each thread records the lowest address proven usable, proves further down by allocating when a check needs it, and
// otherwise only compares addresses. Nothing here depends on which engine runs or how the thread was entered.
internal sealed partial class Agent
{
    /// <summary>Stack that the frames between a check in the engine and the next call of host code may take.</summary>
    internal const int FrameMargin = 32 << 10;

    private const int StackStep = 32 << 10;

    /// <summary>What the runtime has made sure is free when it says there is stack, with room to spare.</summary>
    private const int RuntimeMinimum = 96 << 10;

    /// <summary>A thread smaller than this keeps only the runtime's own minimum, which is about a quarter of it or more.</summary>
    private const int SmallThread = 384 << 10;

    /// <summary>A thread this large keeps <see cref="LargeThreadReserve"/> unless the host says what to keep.</summary>
    private const int LargeThread = 52 * StackStep;

    private const int LargeThreadReserve = 1152 << 10;

    private const int LeftToScript = 256 << 10;

    /// <summary>Proven beyond what a check needs, so that a recursion going deeper does not prove again at every level.</summary>
    private const int Headroom = 256 << 10;

    /// <summary>The highest address of this thread's stack that an engine has been at, which with the lowest gives its size.</summary>
    [ThreadStatic]
    private static nuint t_top;

    /// <summary>All of this thread's stack from here up is known to be usable.</summary>
    [ThreadStatic]
    private static nuint t_low;

    /// <summary>Whether <see cref="t_low"/> is as far down as the thread's stack goes.</summary>
    [ThreadStatic]
    private static bool t_atBottom;

    /// <summary>Called as the host enters an engine: the higher up that happens, the more of the thread is known.</summary>
    internal static void NoteStackEntry()
    {
        nuint here = StackAddress.Current();
        if (here > t_top)
        {
            t_top = here;
        }

        if (t_low == 0)
        {
            t_low = here;
        }
    }

    /// <summary>
    /// Whether there is stack to nest deeper with the reserve still free, <paramref name="margin"/> bytes of it being taken by what is
    /// about to be entered and what runs before the next check.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool HasHostRoom(int margin = FrameMargin) => RuntimeHelpers.TryEnsureSufficientExecutionStack() && KeepsReserve(margin);

    /// <summary>The second half of <see cref="HasHostRoom"/>, for a caller that has just been answered yes at the same depth of the stack.</summary>
    internal bool KeepsReserve(int margin)
    {
        nuint here = StackAddress.Current();
        nint size = (nint)(t_top - t_low);
        int reserve = Reserve(size);

        // Nothing more can be learnt about the thread, or it is known to be large enough for the whole reserve.
        return ((t_atBottom || size >= EnoughSize) && here >= t_low + (nuint)(reserve + margin)) || Prove(margin);
    }

    /// <summary>Proves as much of the thread's stack as this check asks about, then answers it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool Prove(int margin)
    {
        NoteStackEntry();
        nuint here = StackAddress.Current();
        if (!t_atBottom)
        {
            // Far enough to show the whole reserve below here, and that the thread is large enough to give it.
            int whole = Limits.HostStackReserve is { } set ? Math.Clamp(set, 0, 256 << 20) : LargeThreadReserve;
            Extend(Math.Min(here - (nuint)(whole + margin + Headroom), t_top - (nuint)EnoughSize));
        }

        int reserve = Reserve((nint)(t_top - t_low));

        // A thread too small to give more than the runtime's minimum gives that, which the caller has just checked.
        return (reserve == 0 && margin <= FrameMargin) || here >= t_low + (nuint)(reserve + margin);
    }

    /// <summary>
    /// Allocates one block of stack inside another, each after the runtime has said that its own larger minimum is free, until
    /// <paramref name="target"/> is proven or the bottom is reached.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Extend(nuint target)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            t_atBottom = true;
            return;
        }

        nuint proven = StackAddress.Current() - RuntimeMinimum;
        if (proven < t_low)
        {
            t_low = proven;
        }

        if (t_low > target)
        {
            // Zeroing the block writes it from page to page, so it is there afterwards on systems that grow a stack a page at a time.
            Span<byte> block = stackalloc byte[StackStep];
            Extend(target);
            Touch(block);
        }
    }

    // Keeps the block allocated while the calls below it run.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Touch(Span<byte> block) => block[0] = 1;

    /// <summary>
    /// The reserve a thread of <paramref name="size"/> bytes gives. With none set in the limits: half of the thread up to
    /// <see cref="EngineLimits.SmallThreadStackReserve"/>, and <see cref="LargeThreadReserve"/> on a large one. A value the host set is
    /// given as far as half of the thread, or for one above the small-thread value all but <see cref="LeftToScript"/>, so that script
    /// keeps its share.
    /// </summary>
    private int Reserve(nint size)
    {
        if (size < SmallThread)
        {
            return 0;
        }

        int half = (int)Math.Min(size / 2, int.MaxValue);
        if (Limits.HostStackReserve is not { } set)
        {
            return size >= LargeThread ? LargeThreadReserve : Math.Min(EngineLimits.SmallThreadStackReserve, half);
        }

        int asked = Math.Clamp(set, 0, 256 << 20);
        int share = asked > EngineLimits.SmallThreadStackReserve ? (int)Math.Max(half, Math.Min(size - LeftToScript, int.MaxValue)) : half;
        return Math.Min(asked, share);
    }

    /// <summary>A thread at least this large gives the whole reserve, so its size need not be known more exactly.</summary>
    private int EnoughSize => Limits.HostStackReserve is { } set
        ? Math.Clamp(set, 0, 256 << 20) is var asked && asked > EngineLimits.SmallThreadStackReserve ? asked + LeftToScript : Math.Max(2 * asked, SmallThread)
        : LargeThread;

    /// <summary>Estimated stack of one compiled frame; generous, since the runtime decides the real size.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CompiledMargin(FunctionCode code) => FrameMargin + ((code.NumLocals + code.StackSize) << 5) + (code.Ops.Length << 4);
}
