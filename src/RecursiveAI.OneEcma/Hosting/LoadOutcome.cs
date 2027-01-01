using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>How a module load request ended. The numbers are the record log's encoding of the outcome (0 and 1 are the original "none" and "source" of a synchronous resolve).</summary>
internal enum LoadKind : byte
{
    NotFound = 0,
    Source = 1,
    Json = 2,
    Exports = 3,
    Fail = 4,
    FailValue = 5,

    /// <summary>A value the log cannot hold as data; only written next to a not-replayable mark.</summary>
    Opaque = 6,

    /// <summary>A module the host built as a syntax tree in memory (an id and the tree's number in the log's tree list).</summary>
    Tree = 7,
}

/// <summary>The result of a module load request, before the engine acts on it.</summary>
internal sealed class LoadOutcome
{
    internal LoadKind Kind;
    internal string Id = string.Empty;
    internal string Text = string.Empty;

    /// <summary>For <see cref="LoadKind.Source"/>: saves parsing <see cref="Text"/>. Never written to the log; a replay parses the text.</summary>
    internal PreparedSource? Prepared;

    /// <summary>Read from a log: where the text of a placed or separately named module stood.</summary>
    internal Text.SourceText? Placed;
    internal string ErrorKind = "Error";
    internal Syntax.BuiltUnit? Unit;
    internal string[] Names = [];
    internal JsValue[] Values = [];
    internal Exception? Cause;

    /// <summary>Makes the values on the engine's thread (see <see cref="ModuleLoadRequest.CompleteSynthetic(string, Func{JsRealm, JsValue})"/>); null once made.</summary>
    internal Func<JsRealm, (string[] Names, JsValue[] Values)>? Factory;

    /// <summary>Runs the factory, if any. A failure becomes a failed outcome. Must run on the engine's thread.</summary>
    internal void Realize(ScriptEngine? engine, Realm realm)
    {
        Func<JsRealm, (string[] Names, JsValue[] Values)>? make = Factory;
        if (make is null || engine is null)
        {
            return;
        }

        Factory = null;
        try
        {
            (Names, Values) = engine.Guard(
                () =>
                {
                    try
                    {
                        return make(engine.RealmFor(realm));
                    }
                    catch (Exception e) when (Faults.NoteHost(e, "synthetic module factory"))
                    {
                        throw; // the filter declines: never reached
                    }
                },
                default,
                realm);
        }
        catch (JsException e)
        {
            Kind = LoadKind.FailValue;
            Values = [e.Value];
        }
        catch (Exception e) when (e is not (JsLimitException or OperationCanceledException))
        {
            Kind = LoadKind.Fail;
            ErrorKind = "Error";
            Text = e.GetType().Name + ": " + e.Message;
            Cause = e;
        }
    }

    /// <summary>Writes the outcome after its tag (<see cref="LogTag.Resolve"/> or <see cref="LogTag.LoadDone"/>).</summary>
    internal void Write(RecordLog log)
    {
        LoadKind kind = Kind;
        if (kind is LoadKind.Exports or LoadKind.FailValue)
        {
            foreach (JsValue v in Values)
            {
                if (!ValueCodec.CanEncode(v))
                {
                    log.MarkNotReplayable("a module was created from a value that is not data (a function or host object)");
                    kind = LoadKind.Opaque;
                    break;
                }
            }
        }

        log.Byte((byte)kind);
        switch (kind)
        {
            case LoadKind.Source:
            case LoadKind.Json:
                // A placed module is logged under the name that says how to make it again.
                log.Str(Prepared is { } p && p.Id == Id && ReferenceEquals(p.Source.Text, Text) ? p.Source.Key : Id);
                log.Str(Text);
                break;
            case LoadKind.Tree:
                log.Str(Id);
                log.Varint((ulong)log.AddTree(Unit!));
                break;
            case LoadKind.Exports:
                log.Str(Id);
                log.Varint((ulong)Names.Length);
                for (int i = 0; i < Names.Length; i++)
                {
                    log.Str(Names[i]);
                    ValueCodec.Encode(log, Values[i]);
                }

                break;
            case LoadKind.Fail:
                log.Str(ErrorKind);
                log.Str(Text);
                break;
            case LoadKind.FailValue:
                ValueCodec.Encode(log, Values[0]);
                break;
        }
    }

    internal static LoadOutcome Read(LogReader r, Realm realm)
    {
        var o = new LoadOutcome { Kind = (LoadKind)r.Next() };
        switch (o.Kind)
        {
            case LoadKind.NotFound:
            case LoadKind.Opaque:
                break;
            case LoadKind.Source:
            case LoadKind.Json:
                o.Id = r.Str();
                o.Text = r.Str();
                if (o.Kind == LoadKind.Source && RecursiveAI.OneEcma.Text.SourceText.FromKey(o.Text, o.Id) is { } placed)
                {
                    o.Placed = placed;
                    o.Id = placed.Id ?? placed.Name;
                }

                break;
            case LoadKind.Tree:
                o.Id = r.Str();
                o.Unit = r.Tree(checked((int)r.Varint()));
                break;
            case LoadKind.Exports:
                o.Id = r.Str();
                int n = checked((int)r.Varint());
                o.Names = new string[n];
                o.Values = new JsValue[n];
                for (int i = 0; i < n; i++)
                {
                    o.Names[i] = r.Str();
                    o.Values[i] = ValueCodec.Decode(r, realm);
                }

                break;
            case LoadKind.Fail:
                o.ErrorKind = r.Str();
                o.Text = r.Str();
                break;
            case LoadKind.FailValue:
                o.Values = [ValueCodec.Decode(r, realm)];
                break;
            default:
                throw new FormatException("Bad module load outcome in the record log.");
        }

        return o;
    }

    internal static void Skip(LogReader r)
    {
        switch ((LoadKind)r.Next())
        {
            case LoadKind.NotFound:
            case LoadKind.Opaque:
                break;
            case LoadKind.Source:
            case LoadKind.Json:
                r.Str();
                r.Str();
                break;
            case LoadKind.Tree:
                r.Str();
                r.Varint();
                break;
            case LoadKind.Exports:
                r.Str();
                for (ulong n = r.Varint(); n > 0; n--)
                {
                    r.Str();
                    ValueCodec.Skip(r);
                }

                break;
            case LoadKind.Fail:
                r.Str();
                r.Str();
                break;
            case LoadKind.FailValue:
                ValueCodec.Skip(r);
                break;
            default:
                throw new FormatException("Bad module load outcome in the record log.");
        }
    }
}
