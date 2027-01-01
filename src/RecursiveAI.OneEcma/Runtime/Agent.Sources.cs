using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

// The sources of forgotten modules. The record log names the source of a frame by a string, and a module loaded again under the
// same id has another source, so a forgotten one gets a key of its own. A replay forgets in the same order and hands out the same
// keys. Both directions are weak: a frame that can still be logged holds its source itself.
internal sealed partial class Agent
{
    private ConditionalWeakTable<SourceText, string>? _retiredKeys;
    private Dictionary<string, WeakReference<SourceText>>? _retired;
    private long _retirements;
    private List<SourceText>? _replayHeld;

    internal void RetireSource(SourceText source, bool replaying)
    {
        // A host's captured async context can keep an old source alive in the recording. A replay has no such host object, so it
        // keeps them all, as it keeps released realms.
        if (replaying)
        {
            (_replayHeld ??= []).Add(source);
        }

        // Another realm may have loaded its own module under this id since; that one stays.
        if (Sources.TryGetValue(source.Key, out SourceText? current) && ReferenceEquals(current, source))
        {
            Sources.Remove(source.Key);
        }

        // A NUL cannot occur in a file name, so a key is never taken for one.
        string key = "\0" + (++_retirements).ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
        (_retiredKeys ??= new()).AddOrUpdate(source, key);
        (_retired ??= new(StringComparer.Ordinal))[key] = new WeakReference<SourceText>(source);
    }

    /// <summary>Drops the entries of sources that have been collected.</summary>
    internal void PruneRetiredSources()
    {
        if (_retired is null)
        {
            return;
        }

        foreach ((string key, WeakReference<SourceText> source) in _retired)
        {
            if (!source.TryGetTarget(out _))
            {
                _retired.Remove(key);
            }
        }
    }

    /// <summary>The string the record log names <paramref name="source"/> by.</summary>
    internal string SourceKey(SourceText source)
        => _retiredKeys is not null && _retiredKeys.TryGetValue(source, out string? key)
            && !(Sources.TryGetValue(source.Key, out SourceText? current) && ReferenceEquals(current, source))
            ? key
            : source.Key;

    internal bool TryFindSource(string key, [NotNullWhen(true)] out SourceText? source)
    {
        if (Sources.TryGetValue(key, out source))
        {
            return true;
        }

        source = null;
        return _retired is not null && _retired.TryGetValue(key, out WeakReference<SourceText>? weak) && weak.TryGetTarget(out source);
    }
}
