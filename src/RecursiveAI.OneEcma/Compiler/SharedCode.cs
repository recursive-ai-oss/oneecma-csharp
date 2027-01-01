using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

// The bytecode of one prepared source, compiled once and run by any number of engines and realms.
//
// Compiling is a pure function of the source, the scopes around a function and two settings of the engine, so its product can be
// shared. What a running function writes to (inline caches, pools of frames and environments, compiled forms, counters, the
// identity of a tagged template's site, constant arrays) must not be: realms of different origins run side by side.
//
// The rule that keeps them apart: a template is a FunctionCode that is never run, never written after it is published and never
// handed out. Every evaluation gets a copy of its own (FunctionCode.Instantiate), which takes over only the arrays that nothing
// writes: the instructions, source positions, constants (numbers, strings and BigInts) and declaration lists. A template refers
// to nothing of any engine, so it cannot keep a released realm alive. Nothing of it is billed, as nothing of bytecode ever was.
internal sealed class SharedCode
{
    // Every instance of the process that is still alive, so that a host short of memory can let go of all templates. One is listed when
    // it is made and held weakly, so that it goes with its source. The list is changed only under the gate and read without it: an
    // entry that is taken out keeps its link to the rest, so a reader on it goes on. Nothing here has an initializer, so that
    // releasing runs no type initializer, which could allocate.
    private static Listed? s_listed;
    private static int s_count;
    private static int s_pruneAt;

    // By the two settings the compiler reads: fast mode and proper tail calls.
    private readonly FunctionCode?[] _templates = new FunctionCode?[4];

    // Settings an engine has compiled for once. Only from the second time on is a template made: most sources of a process that
    // are run once are run once only, and a template would keep their bytecode after the engine is gone.
    private int _seen;

    private sealed class Listed(SharedCode code, Listed? next)
    {
        internal readonly WeakReference<SharedCode> Code = new(code);
        internal Listed? Next = next;
    }

    private static class Gate
    {
        internal static readonly Lock Lock = new();
    }

    internal SharedCode()
    {
        lock (Gate.Lock)
        {
            if (s_count >= s_pruneAt)
            {
                Prune();
            }

            Volatile.Write(ref s_listed, new Listed(this, s_listed));
            s_count++;
        }
    }

    // Takes out the entries of sources that are gone. Done again only once the list has doubled, so listing stays cheap.
    private static void Prune()
    {
        Listed? previous = null;
        for (Listed? entry = s_listed; entry is not null; entry = entry.Next)
        {
            if (entry.Code.TryGetTarget(out _))
            {
                previous = entry;
                continue;
            }

            if (previous is null)
            {
                Volatile.Write(ref s_listed, entry.Next);
            }
            else
            {
                Volatile.Write(ref previous.Next, entry.Next);
            }

            s_count--;
        }

        s_pruneAt = Math.Max(64, s_count * 2);
    }

    /// <summary>Lets go of every template in the process. Takes no lock, allocates nothing and does not throw.</summary>
    internal static void ReleaseAll()
    {
        for (Listed? entry = Volatile.Read(ref s_listed); entry is not null; entry = Volatile.Read(ref entry.Next))
        {
            if (entry.Code.TryGetTarget(out SharedCode? code))
            {
                code.Release();
            }
        }
    }

    /// <summary>The templates made so far, for tests.</summary>
    internal IEnumerable<FunctionCode> Templates => _templates.OfType<FunctionCode>();

    /// <summary>A function to run in the current engine: a copy of the template, or what <paramref name="compile"/> makes of the tree.</summary>
    /// <param name="parsed">The parse the root is compiled from.</param>
    /// <param name="compile">Compiles the root; its second argument says that the product is to be a template.</param>
    internal FunctionCode Instantiate(ParseResult parsed, Func<ParseResult, bool, FunctionCode> compile)
    {
        Agent? agent = Agent.CurrentOrNull;
        int key = (agent is { FastMode: true } ? 1 : 0) | (agent is { ProperTailCalls: true } ? 2 : 0);
        FunctionCode? template = Volatile.Read(ref _templates[key]);
        if (template is null)
        {
            // Two engines that both come first each compile for themselves, which costs one template's delay and nothing else.
            if ((Volatile.Read(ref _seen) & (1 << key)) == 0)
            {
                Interlocked.Or(ref _seen, 1 << key);
                return compile(parsed, false);
            }

            FunctionCode made = compile(parsed, true);
            template = Interlocked.CompareExchange(ref _templates[key], made, null) ?? made;
        }

        return template.Instantiate();
    }

    // The functions made from a template keep what they use.
    private void Release()
    {
        for (int i = 0; i < _templates.Length; i++)
        {
            Volatile.Write(ref _templates[i], null);
        }
    }
}

internal sealed partial class FunctionCode
{
    /// <summary>On a function not yet compiled that was copied from a template: where its bytecode is to come from.</summary>
    internal FunctionCode? Origin;

    /// <summary>On a template not yet compiled: its bytecode, once some engine has compiled it. Itself a template.</summary>
    internal FunctionCode? Body;

    internal FunctionCode ShallowCopy() => (FunctionCode)MemberwiseClone();

    /// <summary>A copy of this template for one evaluation to run.</summary>
    internal FunctionCode Instantiate()
    {
        var root = ShallowCopy();
        if (Pending is not null)
        {
            root.Origin = this;
        }
        else
        {
            root.OwnBody();
        }

        return root;
    }

    /// <summary>Gives a function copied from a template the bytecode of <paramref name="body"/>, the compiled form of that template.</summary>
    internal void TakeBody(FunctionCode body)
    {
        // Only what compiling a body sets. The rest was set by the function around it, and this one has it already.
        Ops = body.Ops;
        SpanStart = body.SpanStart;
        SpanEnd = body.SpanEnd;
        Pos = body.Pos;
        ValueSpans = body.ValueSpans;
        Consts = body.Consts;
        Names = body.Names;
        LazyText = body.LazyText;
        Functions = body.Functions;
        Scopes = body.Scopes;
        Tables = body.Tables;
        Caches = body.Caches;
        Literals = body.Literals;
        NumLocals = body.NumLocals;
        BindingLocals = body.BindingLocals;
        StackSize = body.StackSize;
        LazyArgumentsMap = body.LazyArgumentsMap;
        FuncScope = body.FuncScope;
        OwnBody();
        Origin = null;
        Pending = null;
    }

    // Replaces, in a copy, everything reachable from it that running it writes to. Functions compiled along with the one around
    // them can nest as deeply as the source does, so this is a loop.
    private void OwnBody()
    {
        List<FunctionCode>? nested = null;
        for (FunctionCode code = this; ;)
        {
            code.OwnParts(ref nested);
            if (nested is not { Count: > 0 })
            {
                return;
            }

            code = nested[^1];
            nested.RemoveAt(nested.Count - 1);
        }
    }

    private void OwnParts(ref List<FunctionCode>? nested)
    {
        if (Caches.Length > 0)
        {
            Caches = new PropCache?[Caches.Length];
        }

        // A callee text left to the source is cut into its place the first time an error needs it (NameAt).
        if (LazyText is not null)
        {
            Names = (string[])Names.Clone();
        }

        if (Scopes.Length > 0)
        {
            var scopes = new ScopeInfo[Scopes.Length];
            for (int i = 0; i < scopes.Length; i++)
            {
                scopes[i] = Scopes[i].Copy();
                if (ReferenceEquals(FuncScope, Scopes[i]))
                {
                    FuncScope = scopes[i];
                }
            }

            Scopes = scopes;
        }

        if (Functions.Length > 0)
        {
            var functions = new FunctionCode[Functions.Length];
            for (int i = 0; i < functions.Length; i++)
            {
                FunctionCode template = Functions[i];
                FunctionCode copy = functions[i] = template.ShallowCopy();

                // The template may have its bytecode by now. The copy reaches it through Origin, so that letting go of a template lets
                // go of its bytecode too.
                copy.Body = null;
                if (template.Pending is not null)
                {
                    copy.Origin = template;
                }
                else
                {
                    (nested ??= []).Add(copy);
                }
            }

            Functions = functions;
        }

        if (Tables.Length > 0)
        {
            object[] tables = (object[])Tables.Clone();
            for (int i = 0; i < tables.Length; i++)
            {
                tables[i] = tables[i] switch
                {
                    // A realm keeps one template object for each site, and each evaluation of a source has sites of its own (13.2.8.4).
                    TemplateSite site => new TemplateSite(site.Cooked, site.Raw),

                    // The elements of a constant array literal, which arrays read until their first write.
                    JsValue[] constants => constants.AsSpan().ToArray(),

                    // Read only: the map of a mapped arguments object, the declarations of a script, a using declaration.
                    int[] or GlobalDeclsView or UsingSite => tables[i],
                    var other => throw new InvalidOperationException("shared code holds a table of an unknown kind: " + other.GetType().Name),
                };
            }

            Tables = tables;
        }
    }
}
