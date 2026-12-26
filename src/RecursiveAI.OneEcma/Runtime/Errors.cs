using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>A JavaScript exception in flight, or one that reached the host: carries the thrown value and, for Error objects, the captured frames.</summary>
public sealed class JsException : Exception
{
    /// <summary>Creates an exception that throws <paramref name="value"/> into script; host callbacks use it to throw a script value.</summary>
    /// <param name="value">The value to throw, usually an error made with <see cref="JsRealm.NewError"/>.</param>
    public JsException(JsValue value)
        : base(Describe(value))
    {
        Value = value;
    }

    internal JsException(JsValue value, Exception? inner)
        : base(Describe(value), inner)
    {
        Value = value;
    }

    /// <summary>The thrown value.</summary>
    public JsValue Value { get; }

    /// <summary>
    /// Where the value was thrown out of script: for a <c>throw</c> statement the statement, for an error the engine raised the operation
    /// that failed, for a rejected promise the place its reason was thrown or passed to <c>reject</c>. It differs from the first frame of
    /// <see cref="Frames"/>, which says where an error object was created, when the error is thrown again elsewhere. A value passed
    /// through <c>finally</c> keeps its site; a <c>throw</c> in a <c>catch</c> block is a new one. Null when no script was involved, such
    /// as for an exception the host creates itself or a source that does not parse.
    /// </summary>
    public StackFrameInfo? ThrowSite => _throwSite ??= Site.ToInfo() ?? FirstScriptFrame();

    private StackFrameInfo? _throwSite;

    /// <summary>The same place in the form the engine carries it, set where the exception leaves script.</summary>
    internal ThrowPoint Site { get; set; }

    /// <summary>
    /// A script threw this and only frameless activations made it a .NET exception: between frames the interpreter would have unwound to the
    /// handler (Vm.Unwound). False for an error the engine raised, and once a built-in is between the throw and the handler.
    /// </summary>
    internal bool ByFrameless { get; set; }

    /// <summary>Fixes <see cref="ThrowSite"/> with the original position added, for a host that asked for source maps in stacks.</summary>
    internal void MapThrowSite(Agent agent)
    {
        if (agent.StackMaps is not null && ThrowSite is { Original: null } site)
        {
            var one = new List<StackFrameInfo> { site };
            agent.ApplySourceMaps(one);
            _throwSite = one[0];
        }
    }

    private StackFrameInfo? FirstScriptFrame()
    {
        foreach (StackFrameInfo f in Frames)
        {
            if (!f.IsNative && !f.IsHost)
            {
                return f;
            }
        }

        return null;
    }

    /// <summary>The diagnostic describing the failure, set when the exception leaves the engine.</summary>
    public Diagnostics.Diagnostic? Report { get; internal set; }

    /// <summary>Script frames where the error was created, innermost first (empty for non-errors).</summary>
    public IReadOnlyList<StackFrameInfo> Frames => (Value.Ref as JsError)?.Frames ?? [];

    private static string Describe(JsValue v)
    {
        if (v.Ref is JsError e)
        {
            string name = e.Shape.Lookup("name", out _) >= 0 || e.Proto is not null ? "Error" : "Error";
            string msg = "";
            if (e.Shape.Lookup("message", out _) is int s and >= 0 && e.Slots[s].IsString)
            {
                msg = e.Slots[s].AsString;
            }

            JsObject? p = e.Proto;
            if (p is not null && p.Shape.Lookup("name", out _) is int ns and >= 0 && p.Slots[ns].IsString)
            {
                name = p.Slots[ns].AsString;
            }

            // An own name (DataCloneError, or one a host set) wins over the prototype's.
            if (e.Shape.Lookup("name", out PropFlags nf) is int own and >= 0 && (nf & PropFlags.Accessor) == 0 && e.Slots[own].IsString)
            {
                name = e.Slots[own].AsString;
            }

            return msg.Length == 0 ? name : name + ": " + msg;
        }

        return "Uncaught " + Ops.DebugString(v);
    }
}

/// <summary>Factory for the exceptions built-ins throw (the messages follow V8's wording).</summary>
internal static class Errors
{
    internal static JsException Type(string message) => Make("TypeError", message);

    /// <summary>The error for a call of something else: <paramref name="callee"/> is the callee's text, or after a <c>\u0003</c> the whole message.</summary>
    internal static JsException NotAFunction(string callee) => Type(callee is ['\u0003', ..] ? callee[1..] : callee + " is not a function");

    internal static JsException Range(string message) => Make("RangeError", message);

    internal static JsException Reference(string message) => Make("ReferenceError", message);

    internal static JsException Syntax(string message) => Make("SyntaxError", message);

    /// <summary>An error created in <paramref name="realm"/> rather than in the realm that is running (cross-realm calls, 10.2.1 and 10.2.2).</summary>
    internal static JsException In(Realm realm, string kind, string message) => new(JsValue.FromObject(realm.NewError(kind, message)));

    internal static JsException Make(string kind, string message)
    {
        Realm r = Agent.Current.Realm;
        return new JsException(JsValue.FromObject(r.NewError(kind, message)));
    }

    /// <summary>The first line of <c>stack</c>: the error's name and message joined as <c>Error.prototype.toString</c> does, read without running script.</summary>
    internal static string Header(JsObject e)
    {
        string name = "Error";
        int links = 0;
        for (JsObject? q = e; q is not null; q = q.Proto)
        {
            Agent.Link(ref links);
            int ns = q.Shape.Lookup("name", out PropFlags nf);
            if (ns >= 0)
            {
                if ((nf & PropFlags.Accessor) == 0 && !q.Slots[ns].IsUndefined)
                {
                    name = q.Slots[ns].IsString ? q.Slots[ns].AsString : Ops.DebugString(q.Slots[ns]);
                }

                break;
            }
        }

        string message = string.Empty;
        int ms = e.Shape.Lookup("message", out PropFlags mf);
        if (ms >= 0 && (mf & PropFlags.Accessor) == 0 && !e.Slots[ms].IsUndefined)
        {
            message = e.Slots[ms].IsString ? e.Slots[ms].AsString : Ops.DebugString(e.Slots[ms]);
        }

        return name.Length == 0 ? message : message.Length == 0 ? name : name + ": " + message;
    }

    /// <summary>
    /// The name part of a V8 stack line: <c>new Name</c> for a construct call, <c>Type.name</c> for a method call (unless the name
    /// already starts with the type, or is an accessor or symbol-keyed name), <c>async </c> in front for a stitched async frame.
    /// </summary>
    internal static string FrameName(StackFrameInfo f)
    {
        string name = f.Function;
        if (f.IsConstruct)
        {
            name = "new " + (name.Length == 0 ? "<anonymous>" : name);
        }
        else if (f.TypeName is { } type)
        {
            if (name.Length == 0)
            {
                name = type + ".<anonymous>";
            }
            else if (!name.StartsWith(type, StringComparison.Ordinal) && !name.StartsWith("get ", StringComparison.Ordinal)
                && !name.StartsWith("set ", StringComparison.Ordinal) && name[0] != '[')
            {
                name = type + "." + name;
            }
        }

        return f.IsAsync && name.Length > 0 ? "async " + name : name;
    }

    /// <summary>Formats the V8 <c>stack</c> text: header line then "    at ..." frames.</summary>
    internal static string FormatStack(string header, IReadOnlyList<StackFrameInfo> frames)
    {
        var sb = new StringBuilder(header);
        foreach (StackFrameInfo f in frames)
        {
            sb.Append("\n    at ").Append(FrameText(f));
        }

        return sb.ToString();
    }

    /// <summary>The text after <c>at </c> in one stack line: <c>name (file:line:column)</c>, or just the location for an anonymous frame.</summary>
    internal static string FrameText(StackFrameInfo f)
    {
        if (f.IsHost)
        {
            // A .NET frame: the member, then the file and line when the runtime knows them.
            string file = f.Source.Name;
            if (f.HostLine > 0)
            {
                return f.Function + " (" + file + ":" + f.HostLine.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ")";
            }

            return file.Length > 0 && file != f.Function ? f.Function + " (" + file + ")" : f.Function;
        }

        string loc;
        if (f.IsNative)
        {
            loc = "<anonymous>";
        }
        else if (f.Original is { } o)
        {
            // The host asked for source maps in stacks: the position in the original source.
            loc = o.Source + ":" + o.Line.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ":" + o.Column.ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
        }
        else
        {
            Text.LinePosition p = f.Position;
            loc = f.Source.Name + ":" + p.Line.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ":" + p.Column.ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
        }

        string name = FrameName(f);
        return name.Length == 0 ? loc : name + " (" + loc + ")";
    }
}
