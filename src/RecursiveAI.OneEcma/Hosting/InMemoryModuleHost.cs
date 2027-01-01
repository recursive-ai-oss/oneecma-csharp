using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A host whose modules are strings you add. A specifier that starts with <c>./</c> or <c>../</c> is resolved against the importing
/// module's id, treated as a slash-separated path; any other specifier is looked up as written. It does not touch the file system.
/// </summary>
public class InMemoryModuleHost : DefaultHost
{
    private readonly Dictionary<string, string> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HostModule> _trees = new(StringComparer.Ordinal);

    /// <summary>Creates a host. A seed makes Math.random reproducible.</summary>
    /// <param name="seed">The seed, or <see langword="null"/> for a random one.</param>
    public InMemoryModuleHost(int? seed = null)
        : base(seed)
    {
    }

    /// <summary>Adds (or replaces) a module.</summary>
    /// <param name="id">The module id, such as <c>lib/util.js</c>; it is also the file name in reports.</param>
    /// <param name="source">The module source.</param>
    /// <returns>This host, for chaining.</returns>
    public InMemoryModuleHost Add(string id, string source)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(source);
        _modules[id] = source;
        _trees.Remove(id);
        return this;
    }

    /// <summary>Adds (or replaces) a module the host built as a syntax tree, so an <c>import</c> of <paramref name="id"/> loads the tree.</summary>
    /// <param name="id">The module id; it is also the file name in reports.</param>
    /// <param name="tree">A module tree built with <see cref="Syntax.SyntaxFactory"/>.</param>
    /// <param name="original">The text the tree's spans point into; reports show its snippets.</param>
    /// <returns>This host, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public InMemoryModuleHost Add(string id, Syntax.Program tree, Text.SourceText original)
    {
        ArgumentNullException.ThrowIfNull(id);
        _trees[id] = new HostModule(id, tree, original);
        _modules.Remove(id);
        return this;
    }

    /// <summary>Adds (or replaces) a module prepared with <see cref="PreparedSource.Module(string, string, CancellationToken)"/>, which hosts serving several engines can share.</summary>
    /// <param name="module">The prepared module; its name is the module id.</param>
    /// <returns>This host, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="module"/> is a classic script.</exception>
    public InMemoryModuleHost Add(PreparedSource module)
    {
        var built = new HostModule(module);
        _trees[built.Id] = built;
        _modules.Remove(built.Id);
        return this;
    }

    /// <inheritdoc/>
    public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
    {
        string id = specifier;
        if (referrerId is not null && (specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal)))
        {
            var parts = new List<string>(referrerId.Split('/'));
            parts.RemoveAt(parts.Count - 1);
            foreach (string seg in specifier.Split('/'))
            {
                if (seg == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else if (seg != "." && seg.Length > 0)
                {
                    parts.Add(seg);
                }
            }

            id = new StringBuilder().AppendJoin('/', parts).ToString();
        }

        if (_trees.TryGetValue(id, out HostModule? built))
        {
            return built;
        }

        return _modules.TryGetValue(id, out string? source) ? new HostModule(id, source) : null;
    }
}
