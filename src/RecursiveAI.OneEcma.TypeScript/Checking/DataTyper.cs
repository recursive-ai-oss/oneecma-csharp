using System.Numerics;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>Types a <c>&lt;data&gt;</c> value by its shape.</summary>
internal static class DataTyper
{
    public static TypeSymbol Infer(TypeStore s, object? v) => DeepSource.Checked(v) switch
    {
        null => s.Null,
        bool => s.Boolean,
        string => s.String,
        int or long or double or float or decimal or BigInteger => s.Number,
        System.Collections.IDictionary d => s.NewObject(
            [.. d.Keys.Cast<object>().Select(k => new MemberSymbol(Convert.ToString(k, System.Globalization.CultureInfo.InvariantCulture) ?? "", Infer(s, d[k])) { Kind = MemberKind.Property })],
            [], [], null, null, []),
        System.Collections.IEnumerable l => s.ArrayOf(ElementType(s, l)),
        _ => s.Any,
    };

    private static TypeSymbol ElementType(TypeStore s, System.Collections.IEnumerable l)
    {
        var types = new List<TypeSymbol>();
        foreach (var e in l)
        {
            types.Add(Infer(s, e));
        }

        return types.Count == 0 ? s.Any : s.Union(types);
    }
}
