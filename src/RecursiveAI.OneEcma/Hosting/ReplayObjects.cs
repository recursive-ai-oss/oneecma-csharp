namespace RecursiveAI.OneEcma;

/// <summary>
/// The objects a replay has numbered that the log names again further on. The host may keep an object the script has dropped
/// and hand it back later, so the replay has to hold it; but only until the last event that names it has been read, or a long
/// run's replay would keep every object that ever crossed. Positions are those of the replay's reader, which only goes back
/// within an event it has not finished.
/// <para>Until the last event that says a weak target died, every numbered object is held, named again or not. Whether a
/// <c>FinalizationRegistry</c> is still reachable decides whether its cleanup runs, a host may be all that reaches one,
/// perhaps through other objects, and the log does not say what the host kept.</para>
/// </summary>
internal sealed class ReplayObjects
{
    private readonly Dictionary<int, JsObject> _held = [];

    // For each number the log names: where its last name ends.
    private readonly Dictionary<int, int> _lastName;

    // The same, in the order of the log: the numbers to let go of as the reader passes them.
    private readonly int[] _ends;
    private readonly int[] _ids;
    private int _next;

    // Everything numbered so far, while a death is still ahead: up to where the last one ends.
    private readonly int _lastDeath;
    private List<JsObject>? _all;

    internal ReplayObjects(Dictionary<int, int> lastName, int lastDeath)
    {
        _lastDeath = lastDeath;
        _all = lastDeath > 0 ? [] : null;
        _lastName = lastName;
        _ends = new int[lastName.Count];
        _ids = new int[lastName.Count];
        lastName.Values.CopyTo(_ends, 0);
        lastName.Keys.CopyTo(_ids, 0);
        Array.Sort(_ends, _ids);
    }

    /// <summary>Holds a newly numbered object if the log names it after <paramref name="position"/>.</summary>
    internal void Add(int id, JsObject o, int position)
    {
        Release(position);
        if (position <= _lastDeath)
        {
            _all?.Add(o);
        }

        if (_lastName.TryGetValue(id, out int end) && end > position)
        {
            _held.Add(id, o);
        }
    }

    /// <summary>The object with this number, whose name ends at <paramref name="position"/>; null when the replay has none.</summary>
    internal JsObject? Take(int id, int position)
    {
        _held.TryGetValue(id, out JsObject? o);
        Release(position);
        return o;
    }

    private void Release(int position)
    {
        // Past the end, not at it: the reader stands there while the deaths are being applied.
        if (position > _lastDeath)
        {
            _all = null;
        }

        while (_next < _ends.Length && _ends[_next] <= position)
        {
            _held.Remove(_ids[_next++]);
        }
    }
}
