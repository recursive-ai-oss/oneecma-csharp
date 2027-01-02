using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>EnumerateObjectProperties (14.7.5.9): own enumerable string keys of the object, then of each prototype, skipping shadowed and deleted keys.</summary>
internal sealed class ForInState
{
    /// <summary>How many walks ended early because no prototype had an enumerable key; tests use it to prove built-in chains take the shortcut.</summary>
    internal static int Shortcuts;

    private JsObject? _current;
    private HashSet<string>? _visited;
    private List<PropertyKey>? _keys;

    // For a plain object the keys come from its shape; while the object keeps that shape they are all still there and enumerable.
    private string[]? _plain;
    private Shape? _shape;
    private List<string>? _vanished;
    private int _pos;
    private int _links; // prototypes the walk has moved to or looked over (Agent.Link)

    /// <summary>The key list of an earlier walk, empty, for the next one that needs a list.</summary>
    private List<PropertyKey>? _spareKeys;

    private HashSet<string>? _spareVisited;

    private const int MaxSpareKeys = 256;

    private ForInState()
    {
    }

    /// <summary>A walk over <paramref name="v"/>, in the object of the last walk that ran to its end when there is one.</summary>
    internal static ForInState Start(Agent ag, JsValue v)
    {
        JsObject? o = v.IsNullish ? null : Ops.ToObject(v);
        ForInState state = ag.SpareForIn ?? new ForInState();
        ag.SpareForIn = null;
        state._current = o;
        state._links = 0;
        return state;
    }

    /// <summary>
    /// The walk that compiled code has begun over the keys of a plain object's shape (Jit/ForInKeys.cs) and gives up before key
    /// <paramref name="pos"/>, in the state this class would have there: the object lost that shape, the prototypes are to be walked, or the
    /// interpreter goes on with the loop.
    /// </summary>
    internal static ForInState Resume(Agent ag, JsObject o, string[] plain, Shape shape, int pos)
    {
        ForInState state = ag.SpareForIn ?? new ForInState();
        ag.SpareForIn = null;
        state._current = o;
        state._links = 0;
        state._plain = plain;
        state._shape = shape;
        state._pos = pos;
        return state;
    }

    /// <summary>
    /// Whether a walk that yielded all keys of <paramref name="o"/> is at its end: no prototype has an enumerable key (see <see cref="Next"/>).
    /// When the answer is no nothing has been charged, and no script has run.
    /// </summary>
    internal static bool NothingAbove(JsObject o)
    {
        int links = 0;
        for (JsObject? p = o.GetPrototypeOf(); p is not null; p = p.GetPrototypeOf())
        {
            links++;
            if (!p.HasNoEnumerableStringKeys())
            {
                return false;
            }
        }

        Agent.Links(links);
        Shortcuts++;
        return true;
    }

    /// <summary>
    /// Offers a walk that has run to its end to the next one. Only the loop's own stack slot refers to it, and the caller clears
    /// that; a loop left early keeps its walk until the collector takes it.
    /// </summary>
    internal void Release(Agent ag)
    {
        if (_keys is { Capacity: <= MaxSpareKeys })
        {
            _keys.Clear();
            _spareKeys = _keys;
        }

        if (_visited is { Count: <= MaxSpareKeys })
        {
            _visited.Clear();
            _spareVisited = _visited;
        }

        _keys = null;
        _plain = null;
        _shape = null;
        _visited = null;
        _vanished = null;
        ag.SpareForIn = this;
    }

    internal bool Next(out string? key)
    {
        while (_current is not null)
        {
            if (_keys is null && _plain is null)
            {
                if (_current.PlainKeys is { } plain)
                {
                    _plain = plain;
                    _shape = _current.Shape;
                }
                else
                {
                    _keys = _spareKeys ?? [];
                    _spareKeys = null;
                    _current.OwnKeys(_keys);
                }

                _pos = 0;

                // Listing the keys of a large object takes time in proportion to their number, and a loop left at once by break
                // would otherwise pay one step for it.
                int count = _plain?.Length ?? _keys!.Count;
                if (count >= Agent.LongTextChars)
                {
                    Agent.ChargeText(count >> 4);
                }
            }

            while (_pos < (_plain?.Length ?? _keys!.Count))
            {
                PropertyKey k = _plain is not null ? new PropertyKey(_plain[_pos++]) : _keys![_pos++];
                // Until the walk leaves its first object nothing can have been visited before, so the set is not built yet.
                if (k.Ref is not string s || (_visited is not null && _visited.Contains(s)))
                {
                    continue;
                }

                if (_plain is not null && ReferenceEquals(_current.Shape, _shape))
                {
                    _visited?.Add(s);
                    key = s;
                    return true;
                }

                if (!_current.PeekOwnProperty(k, out PropertyDescriptor d))
                {
                    (_vanished ??= []).Add(s);
                    continue;
                }

                _visited?.Add(s);
                if (d.Enumerable)
                {
                    key = s;
                    return true;
                }
            }

            JsObject? next = _current.GetPrototypeOf();
            if (_visited is null)
            {
                // 14.7.5.9: a key of this object hides the same key further up, whether or not it is enumerable. When nothing further up
                // has an enumerable key (Object.prototype never does) there is nothing to hide, so the set is skipped and the walk ends.
                bool more = false;
                int links = 0;
                for (JsObject? p = next; p is not null; p = p.GetPrototypeOf())
                {
                    Agent.Link(ref links);
                    if (!p.HasNoEnumerableStringKeys())
                    {
                        more = true;
                        break;
                    }
                }

                if (!more)
                {
                    Shortcuts++;
                    _current = null;
                    break;
                }

                // The keys this object contributed are those that still existed when their turn came.
                int count = _plain?.Length ?? _keys!.Count;
                _visited = _spareVisited ?? new HashSet<string>(count, StringComparer.Ordinal);
                _spareVisited = null;
                for (int i = 0; i < count; i++)
                {
                    if ((_plain is not null ? _plain[i] : _keys![i].Ref) is string ks && (_vanished is null || !_vanished.Contains(ks)))
                    {
                        _visited.Add(ks);
                    }
                }
            }

            _current = next;
            Agent.Link(ref _links);
            if (_keys is { Capacity: <= MaxSpareKeys })
            {
                _keys.Clear();
                _spareKeys = _keys;
            }

            _keys = null;
            _plain = null;
        }

        key = null;
        return false;
    }
}

/// <summary>The seam where a RegExp implementation plugs in (RegExp literals compile to a call here).</summary>
internal static class RegExpHook
{
    internal static Func<Realm, string, string, JsValue>? Factory;

    internal static JsValue Create(Realm r, string pattern, string flags, LiteralPatterns? literals)
    {
        return Factory is null ? RegExpBuiltins.CreateLiteral(r, pattern, flags, literals) : Factory(r, pattern, flags);
    }
}

internal static partial class Builtins
{
    private static void SetupGlobals(Realm r)
    {
        JsObject g = r.Global;
        r.EvalFunction = r.MethodNow(g, "eval", 1, (t, a, nt) =>
        {
            JsValue x = A(a, 0);
            if (x.IsString)
            {
                return PerformEval(r, x.AsString, x);
            }

            return CodeForEval(r, x) is { } code ? PerformEval(r, code, x) : x;
        });
        r.Intrinsics["%eval%"] = r.EvalFunction;
    }

    /// <summary>PerformEval for indirect eval (19.2.1.1): global scope, sloppy unless the code says otherwise.</summary>
    internal static JsValue PerformEval(Realm r, string src, JsValue argument)
    {
        EnsureCanCompile(r, CompileStringsKind.IndirectEval, [], src, src, [argument]);
        Syntax.ParseResult pr = Syntax.JsParser.Parse(src, new Syntax.ParseOptions { Goal = Syntax.ParseGoal.Eval, FileName = r.Agent.EvalOrigin() ?? "<eval>" });
        if (pr.HasErrors)
        {
            throw Errors.Syntax(pr.Diagnostics[0].Headline);
        }

        FunctionCode code = Compiler.CompileEval(pr.Program, pr.Source, false);
        var f = new Frame(code, r) { Env = null, This = JsValue.FromObject(r.GlobalThis) };
        return Vm.RunEntry(r.Agent, f);
    }


    /// <summary>HostGetCodeForEval (19.2.1.1): the code of an object the host calls code-like, for <c>eval</c> and the function
    /// constructors; null for any other argument.</summary>
    internal static string? CodeForEval(Realm r, JsValue argument) => argument.IsObject ? r.Agent.Host.GetCodeForEval(argument) : null;

    /// <summary>
    /// HostEnsureCanCompileStrings (19.2.1.2): asks the host whether this string may be compiled. A refusal is the EvalError V8 throws, with a
    /// report that names the policy; the host may also throw its own error.
    /// </summary>
    internal static void EnsureCanCompile(Realm r, CompileStringsKind kind, IReadOnlyList<string> parameters, string body, string code, IReadOnlyList<JsValue> arguments)
    {
        string caller = kind switch { CompileStringsKind.IndirectEval or CompileStringsKind.DirectEval => "eval", _ => "Function" };
        string? policy = r.Agent.Host.EnsureCanCompileStrings(new CompileStringsRequest(r, kind, parameters, body, code, arguments, caller));
        if (policy is null)
        {
            return;
        }

        JsException e = Errors.Make("EvalError", "Code generation from strings disallowed for this context");
        var info = new HostErrorInfo { PrimaryLabel = "`" + caller + "` is not allowed to compile a string here" };
        info.Notes.Add("refused by the host's code-generation policy: " + policy);
        info.Help.Add("write the code in the script instead of building it in a string, or ask the host to allow code generation from strings");
        HostErrors.Attach((JsObject)e.Value.Ref!, info);
        throw e;
    }

    // ---- host-defined: print and $262 -------------------------------------------------------------------------------------

    private static void SetupHost(Realm r)
    {
        if (!r.Agent.InstallTest262Host)
        {
            return;
        }

        r.Method(r.Global, "print", 1, (t, a, nt) =>
        {
            r.Agent.Host.Print(a.Length == 0 ? string.Empty : Ops.ToStr(a[0]));
            return default;
        });
        JsObject h = r.NewObject();
        r.Global.DefineDirect("$262", JsValue.FromObject(h), PropFlags.Hidden);
        Realm.Value(h, "global", JsValue.FromObject(r.Global));
        r.Method(h, "gc", 0, (t, a, nt) =>
        {
            r.Agent.Weak.Collect(r.Agent, everything: true);
            return default;
        });
        r.Method(h, "clearKeptObjects", 0, (t, a, nt) =>
        {
            r.Agent.Weak.ClearKept();
            return default;
        });
        r.Method(h, "createRealm", 0, (t, a, nt) =>
        {
            Realm nr = Realm.Create(r.Agent);
            return nr.Global.Get("$262");
        });
        r.Method(h, "evalScript", 1, (t, a, nt) => ScriptRunner.RunScript(r, Ops.ToStr(A(a, 0)), "<evalScript>"));
        r.Method(h, "detachArrayBuffer", 1, (t, a, nt) => BinaryData.HostDetach(A(a, 0)));
        var agent = r.NewObject();
        Realm.Value(h, "agent", JsValue.FromObject(agent));
        var dda = new HtmlDdaObject(r.ObjectPrototype);
        Realm.Value(h, "IsHTMLDDA", JsValue.FromObject(dda));
    }
}

/// <summary>The [[IsHTMLDDA]] test object (B.3.6): typeof is "undefined", falsy, loosely equal to null, callable returning null.</summary>
internal sealed class HtmlDdaObject : JsObject
{
    internal HtmlDdaObject(JsObject proto)
        : base(proto)
    {
    }

    internal override bool IsHtmlDda => true;

    internal override bool IsCallable => true;

    internal override string TypeOfName => "undefined";

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => JsValue.Null;
}
