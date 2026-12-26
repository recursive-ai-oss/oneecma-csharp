namespace RecursiveAI.OneEcma;

/// <summary>
/// Members of a built-in prototype that platform interfaces take over as the realm made them, whatever script has done to the
/// prototype since: an interface can be declared long after script has run. Nothing is kept while the prototype is untouched.
/// Every change to an object with deferred methods finishes it first (<see cref="JsObject.Realize"/>; a write by way of
/// <see cref="JsObject.WatchesWrites"/>), so they are kept then.
/// </summary>
internal sealed class OriginalMembers
{
    internal static readonly OriginalMembers Array = new(0, "entries", "keys", "values", "forEach");
    internal static readonly OriginalMembers Map = new(1, "size", "entries", "keys", "values", "forEach", "has", "get", "set", "delete", "clear");
    internal static readonly OriginalMembers Set = new(2, "size", "entries", "values", "forEach", "has", "add", "delete", "clear");

    internal const int Count = 3;

    private OriginalMembers(int index, params string[] names)
    {
        Index = index;
        Names = names;
    }

    internal int Index { get; }

    internal string[] Names { get; }

    /// <summary>The values of the members of a prototype no script has changed, a getter for an accessor, in the order of <see cref="Names"/>.</summary>
    internal JsValue[] Read(JsObject prototype)
    {
        var values = new JsValue[Names.Length];
        for (int i = 0; i < values.Length; i++)
        {
            prototype.GetOwnProperty(Names[i], out PropertyDescriptor d);
            values[i] = d.IsAccessor ? d.Get : d.Value;
        }

        return values;
    }
}
