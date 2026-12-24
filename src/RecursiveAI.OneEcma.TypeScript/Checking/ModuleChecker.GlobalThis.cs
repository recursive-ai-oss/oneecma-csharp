using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary><c>globalThis</c>: an object holding the global values the file can see.</summary>
internal sealed partial class ModuleChecker
{
    private void DeclareGlobalThis()
    {
        var sym = new Sym("globalThis", SymKind.Global, this) { HasValue = true, IsConst = true };
        sym.ValueThunk = () => GlobalObjectType(sym);
        ModuleScope.Symbols.TryAdd(sym.Name, sym);
    }

    private TypeSymbol GlobalObjectType(Sym self)
    {
        var members = new Dictionary<string, MemberSymbol>(StringComparer.Ordinal);
        TypeSymbol? whole = null;
        // the names a module declares are its own, not properties of the global object
        for (var s = File.IsModule && !IsCell ? ModuleScope.Parent : ModuleScope; s is not null; s = s.Parent)
        {
            foreach (var (name, value) in s.Symbols)
            {
                // `let`, `const` and `class` do not create properties of the global object
                bool lexical = value.Owner is { IsLib: false } && (value.Keyword is "let" or "const" || value.Kind == SymKind.Class);
                if (!value.HasValueFacet || lexical || name == self.Name || members.ContainsKey(name))
                {
                    continue;
                }

                var target = value;
                members.Add(name, new MemberSymbol(Session.Universe, name, () => target.GetValueType() ?? Store.Error) { Kind = MemberKind.Property });
            }
        }

        members[self.Name] = new MemberSymbol(Session.Universe, self.Name, () => whole!) { Kind = MemberKind.Property, IsReadonly = true };
        whole = Store.NewObject([.. members.Values], [], [], null, null, []);
        _globalObject = whole;
        return whole;
    }

    private TypeSymbol? _globalObject;
}
