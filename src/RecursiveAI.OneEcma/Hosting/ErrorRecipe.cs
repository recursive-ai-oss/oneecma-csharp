using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>
/// How to make an error an object guard created again in a replay: its realm, its prototype (a built-in error type, or an object the log
/// has a number for) and the own data properties the guard left on it. The stack is not held: the replay creates the error at the same
/// point of the run, which captures the same one.
/// </summary>
internal sealed class ErrorRecipe
{
    /// <summary>The outcome byte of a recipe in a refusal event, after the outcomes of a host call.</summary>
    internal const byte Outcome = 9;

    private int _realm;
    private string? _builtIn;
    private int _prototypeId;
    private string _kindName = string.Empty;
    private readonly List<(string Key, PropFlags Flags, JsValue Value)> _properties = [];

    /// <summary>The recipe for <paramref name="error"/>, or null when a replay could not make it.</summary>
    internal static ErrorRecipe? Of(JsError error, ScriptEngine engine, JsValue? stack = null)
    {
        var recipe = new ErrorRecipe { _kindName = error.KindName ?? string.Empty };
        JsObject? prototype = error.Shape.Proto;
        if (prototype is null)
        {
            return null;
        }

        (recipe._realm, recipe._builtIn) = engine.ErrorTypeOf(prototype);
        if (recipe._builtIn is null)
        {
            if (!Recorder.TryGetId(prototype, out recipe._prototypeId))
            {
                return null;
            }
        }

        var keys = new List<PropertyKey>();
        error.OwnKeys(keys);
        foreach (PropertyKey key in keys)
        {
            // A caller that says what `stack` holds gets it recorded without the read, which would format it now.
            if (stack is { } text && key.String == "stack" && !error.IsDeferred(key))
            {
                error.Shape.Lookup("stack", out PropFlags stackFlags);
                recipe._properties.Add(("stack", stackFlags, text));
                continue;
            }

            if (key.String is not { } name || error.IsDeferred(key) || !error.PeekOwnProperty(key, out PropertyDescriptor d) || d.IsAccessor)
            {
                return null;
            }

            if (name == "stack" && error.StackPending)
            {
                continue;
            }

            if (!ValueCodec.CanEncode(d.Value))
            {
                return null;
            }

            recipe._properties.Add((name, d.ToFlags(), d.Value));
        }

        return recipe;
    }

    /// <summary>Whether the error's frames are those it would get if it were made here and now, by the way the host made it.</summary>
    internal static bool HasFramesOfThisPoint(JsError error)
    {
        List<StackFrameInfo> here = Agent.Current.CaptureFrames(11);

        // NewErrorObject leaves the host function's own frame out.
        if (error.HostMadeWithPrototype && here.Count > 0 && here[0].IsNative)
        {
            here.RemoveAt(0);
        }

        if (here.Count > 10)
        {
            here.RemoveRange(10, here.Count - 10);
        }

        return error.Frames is { } frames && frames.SequenceEqual(here);
    }

    internal void Write(RecordLog log)
    {
        log.Varint((ulong)_realm);
        log.Byte((byte)(_builtIn is null ? 1 : 0));
        if (_builtIn is null)
        {
            log.Varint((ulong)_prototypeId);
            log.Str(_kindName);
        }
        else
        {
            log.Str(_builtIn);
        }

        log.Varint((ulong)_properties.Count);
        foreach ((string key, PropFlags flags, JsValue value) in _properties)
        {
            log.Str(key);
            log.Byte((byte)flags);
            ValueCodec.Encode(log, value);
        }
    }

    /// <summary>Skips a recipe (its outcome byte already read).</summary>
    internal static void Skip(LogReader r)
    {
        r.Varint();
        if (r.Next() == 1)
        {
            r.SkipObjectNumber();
        }

        r.Str();
        for (ulong n = r.Varint(); n > 0; n--)
        {
            r.Str();
            r.Next();
            ValueCodec.Skip(r);
        }
    }

    /// <summary>Reads a recipe (its outcome byte already read) and makes the error, as the guard did.</summary>
    internal static JsObject Read(LogReader r, Recorder recorder, bool exact = false)
    {
        JsRealm realm = recorder.Engine!.RealmAt(checked((int)r.Varint()));
        bool numbered = r.Next() == 1;
        JsObject? prototype = numbered ? recorder.ById(checked((int)r.Varint())) : null;
        string name = r.Str();
        var properties = new List<(string Key, PropFlags Flags, JsValue Value)>();
        for (ulong n = r.Varint(); n > 0; n--)
        {
            properties.Add((r.Str(), (PropFlags)r.Next(), ValueCodec.Decode(r, realm.Inner)));
        }

        string message = properties.Find(p => p.Key == "message").Value is { IsString: true } m ? m.AsString : string.Empty;
        JsObject error = prototype is null
            ? realm.NewError(name, message).AsObject!
            : realm.NewErrorObject(prototype, name.Length == 0 ? null : name, message);
        if (exact)
        {
            // Only the recorded properties, in their order: a new error brings a message and a stack of its own.
            var own = new List<PropertyKey>();
            error.OwnKeys(own);
            foreach (PropertyKey key in own)
            {
                error.Delete(key);
            }
        }

        foreach ((string key, PropFlags flags, JsValue value) in properties)
        {
            error.DefineDirect(key, value, flags);
        }

        return error;
    }
}
