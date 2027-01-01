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
internal sealed class SharedCode : IReleasable
{
    // By the two settings the compiler reads: fast mode and proper tail calls.
    private readonly FunctionCode?[] _templates = new FunctionCode?[4];

    // Settings an engine has compiled for once. Only from the second time on is a template made: most sources of a process that
    // are run once are run once only, and a template would keep their bytecode after the engine is gone.
    private int _seen;

    internal SharedCode() => Releasables.List(this);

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

    /// <summary>Lets go of the templates; the functions made from them keep what they use.</summary>
    public void Release()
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
