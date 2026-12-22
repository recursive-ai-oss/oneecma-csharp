using System.Collections.Concurrent;

namespace RecursiveAI.OneEcma.Test262;

/// <summary>
/// The sources of one test, prepared once and run by two engines: the first run fills whatever the prepared sources keep between
/// engines, and the second one's result is the test's.
/// </summary>
internal sealed class PreparedRoute
{
    private readonly ConcurrentDictionary<(string Name, string Text, bool Module), PreparedSource> _sources = new();

    internal PreparedSource Script(string text, string name) => _sources.GetOrAdd((name, text, false), static key => PreparedSource.Script(key.Text, key.Name));

    internal HostModule Module(string id, string text) => new(_sources.GetOrAdd((id, text, true), static key => PreparedSource.Module(key.Text, key.Name)));
}
