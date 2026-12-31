using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

// What releasing a realm (ScriptEngine.ReleaseRealm) takes from the agent.
internal sealed partial class Agent
{
    // Every code that has had a frame here: the places (inline caches, free lists) where code of one realm can hold objects of another.
    // The table holds them weakly, but costs every engine that has one an allocation and a finalizer, so the first few codes are simply
    // kept in an array: an engine that runs a little script and goes away pays next to nothing, and one that makes code without end
    // (eval in a loop) soon has a table, so dead code does not pile up.
    internal const int MaxHeldCodes = 32;
    private FunctionCode[]? _heldCodes;
    private int _heldCount;
    private ConditionalWeakTable<FunctionCode, object?>? _codes;

    /// <summary>How many codes are kept alive by the list of codes itself.</summary>
    internal int HeldCodeCount => _heldCount;

    internal void Track(FunctionCode code)
    {
        code.Tracked = true;
        if (_codes is null)
        {
            if (_heldCount < MaxHeldCodes)
            {
                if (_heldCodes is null)
                {
                    _heldCodes = new FunctionCode[4];
                }
                else if (_heldCount == _heldCodes.Length)
                {
                    Array.Resize(ref _heldCodes, _heldCount * 2);
                }

                _heldCodes[_heldCount++] = code;
                return;
            }

            HoldCodesWeakly();
        }

        _codes!.AddOrUpdate(code, null);
    }

    /// <summary>
    /// Moves the codes kept so far to the weak table. A release and a weak-reference collection point need this: what dead code
    /// holds must not stay reachable through the list.
    /// </summary>
    internal void HoldCodesWeakly()
    {
        if (_codes is not null)
        {
            return;
        }

        _codes = new();
        for (int i = 0; i < _heldCount; i++)
        {
            _codes.AddOrUpdate(_heldCodes![i], null);
        }

        _heldCodes = null;
        _heldCount = 0;
    }

    /// <summary>
    /// Empties every inline cache, drops what the free lists no longer count, and takes the realm from the frames they do count, so no
    /// code holds an object it is not using. None of it is visible to a script or billed: the free counts, which the allocation bill
    /// follows, stay as they are.
    /// </summary>
    internal void ForgetCachedReferences()
    {
        // The list would keep the released realm's own code alive, and with it that code's pooled frames, which name the realm.
        HoldCodesWeakly();
        foreach ((FunctionCode code, _) in _codes!)
        {
            Forget(code);
            RearmOptimizer(code);
        }
    }

    private static void Forget(FunctionCode code)
    {
        // Reset where they are: a release happens with nothing running, and replacing them made garbage for every site of every code.
        foreach (PropCache? cache in code.Caches)
        {
            cache?.Reset();
        }

        code.SeenBuiltins = null;
        code.ForgetFeedback();
        RecursiveAI.OneEcma.Jit.Opt.Optimizer.Discard(code);

        // The cells stay, empty: compiled code reads them, and goes the general way where one matches nothing.
        foreach (ref Guess guess in code.Guesses.AsSpan())
        {
            guess.Forget();
        }

        if (code.FreeFrames is { } frames)
        {
            Array.Clear(frames, code.FreeCount, frames.Length - code.FreeCount);

            // A finished frame still names the realm it ran in. Taking it here rather than in Frame.Recycle keeps calls free of the
            // cost; Frame.Obtain gives the frame the callee's realm before anything reads it.
            for (int i = 0; i < code.FreeCount; i++)
            {
                frames[i].Realm = null!;
            }
        }

        foreach (ScopeInfo scope in code.Scopes)
        {
            if (scope.FreeEnvs is { } envs)
            {
                Array.Clear(envs, scope.FreeCount, envs.Length - scope.FreeCount);
            }
        }
    }

    /// <summary>
    /// Forgets where the last values were thrown, once nothing is running. A throw site holds its code, and a code holds its inline
    /// caches and finished frames, so a site left over would keep what ran there, its realm included.
    /// </summary>
    internal void ForgetThrowSites()
    {
        Unwinding = default;
        RejectingAt = default;
        ReactionReasonAt = default;
    }

    /// <summary>Drops the waiters of a released realm and, unless the host keeps them, its queued jobs.</summary>
    internal void Discard(Realm realm)
    {
        // A clean-up job left here by a realm that keeps its promise jobs does nothing when it runs (see the registry's job).
        for (int n = realm.KeepsPromiseJobs ? 0 : Jobs.Count; n > 0; n--)
        {
            var entry = Jobs.Dequeue();
            if (!ReferenceEquals(entry.Realm, realm))
            {
                Jobs.Enqueue(entry);
            }
        }

        AtomicsBuiltin.Discard(this, realm);
        DiscardGuards(realm);
    }
}
