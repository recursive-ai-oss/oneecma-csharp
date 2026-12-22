using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    public SignatureSymbol? SignatureOf(Node fnNode) => _fnInfos.TryGetValue(fnNode, out var i) ? i.Sig : _lambdaCache.FirstOrDefault(kv => ReferenceEquals(kv.Key.Item1, fnNode)).Value.Info?.Sig;

    public TypeSymbol? ClassOf(Node classNode) => _classStates.Values.FirstOrDefault(s => ReferenceEquals(s.Node, classNode))?.Decl;

    public TypeSymbol? TypeOfTopLevel(string name) => ModuleScope.Symbols.TryGetValue(name, out var s) ? s.GetDeclaredType() : null;

    public TypeSymbol? ValueOfTopLevel(string name) => ModuleScope.Symbols.TryGetValue(name, out var s) ? s.GetValueType() : null;

    public IReadOnlyDictionary<string, TypeSymbol> ExportedValues()
    {
        var d = new Dictionary<string, TypeSymbol>();
        foreach (var n in ExportNames())
        {
            if (ResolveExport(n) is { HasValueFacet: true } s && s.GetValueType() is { } t)
            {
                d[n] = t;
            }
        }

        return d;
    }

    public IReadOnlyDictionary<string, TypeSymbol> ExportedTypes()
    {
        var d = new Dictionary<string, TypeSymbol>();
        foreach (var n in ExportNames())
        {
            if (ResolveExport(n) is { HasTypeFacet: true } s && s.GetDeclaredType() is { } t)
            {
                d[n] = t;
            }
        }

        return d;
    }
}
