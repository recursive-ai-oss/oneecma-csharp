using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

// What releasing a realm (ScriptEngine.ReleaseRealm) takes from the agent.
internal sealed partial class Agent
{
    // Every code that has had a frame here: the places (inline caches, free lists) where code of one realm can hold objects of another.
    private ConditionalWeakTable<FunctionCode, object?>? _codes;

    internal void Track(FunctionCode code)
    {
        code.Tracked = true;
        (_codes ??= new()).AddOrUpdate(code, null);
    }

    /// <summary>
    /// Empties every inline cache and drops what the free lists no longer count, so no code holds an object it is not using. Neither
    /// is visible to a script or billed: the free counts, which the allocation bill follows, stay as they are.
    /// </summary>
    internal void ForgetCachedReferences()
    {
        if (_codes is null)
        {
            return;
        }

        foreach ((FunctionCode code, _) in _codes)
        {
            PropCache[] caches = code.Caches;
            for (int i = 0; i < caches.Length; i++)
            {
                caches[i] = new PropCache();
            }

            if (code.FreeFrames is { } frames)
            {
                Array.Clear(frames, code.FreeCount, frames.Length - code.FreeCount);
            }

            foreach (ScopeInfo scope in code.Scopes)
            {
                if (scope.FreeEnvs is { } envs)
                {
                    Array.Clear(envs, scope.FreeCount, envs.Length - scope.FreeCount);
                }
            }
        }
    }

    /// <summary>Drops the queued jobs and waiters of a released realm.</summary>
    internal void Discard(Realm realm)
    {
        for (int n = Jobs.Count; n > 0; n--)
        {
            var entry = Jobs.Dequeue();
            if (!ReferenceEquals(entry.Realm, realm))
            {
                Jobs.Enqueue(entry);
            }
        }

        AtomicsBuiltin.Discard(this, realm);
    }
}
