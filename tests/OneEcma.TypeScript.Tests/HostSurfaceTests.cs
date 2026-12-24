using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>What a host with a REPL, a symbol provider and instrumented classes relies on.</summary>
public sealed class HostSurfaceTests
{
    private static CellResult Check(ReplEnvironment repl, string source) => repl.CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);

    private static void Clean(ReplEnvironment repl, string source)
    {
        var cell = Check(repl, source);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics) + "\n" + source);
    }

    private static void Fails(ReplEnvironment repl, string source, string code)
    {
        var cell = Check(repl, source);
        Assert.Contains(cell.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void The_library_has_imul_getUTCDay_and_getOwnPropertyDescriptor()
    {
        Clean(C.Repl(), """const d = new Date().getUTCDay(); const n = Math.imul(3, 4); const p = Object.getOwnPropertyDescriptor({a: 1}, "a");""");
    }

    [Fact]
    public void A_cell_can_name_types_its_bindings_reach()
    {
        var repl = C.Repl();
        repl.DeclareHost("interface StepResult { ok: boolean }\ninterface Job { run(): StepResult }\ndeclare const job: Job;");
        Clean(C.Repl(), "const unrelated = 1;");

        // a fresh scope that only has the value: the types come from reaching through it
        var job = repl.Bindings["job"];
        var other = C.Repl();
        Fails(other, "let r: StepResult;", "TS2304");
        other.DefineGlobal("job", job);
        Clean(other, "let r: StepResult = job.run();");

        // a cell's own declaration wins
        Clean(other, "interface StepResult { n: number }\nconst mine: StepResult = { n: 1 };");
    }

    [Fact]
    public void A_name_two_reachable_types_share_is_left_out()
    {
        var first = C.Repl();
        first.DeclareHost("interface Item { a: number }\ndeclare const one: Item;");
        var second = C.Repl();
        second.DeclareHost("interface Item { b: number }\ndeclare const two: Item;");
        var repl = C.Repl();
        repl.DefineGlobal("one", first.Bindings["one"]);
        repl.DefineGlobal("two", second.Bindings["two"]);
        Fails(repl, "let x: Item;", "TS2304");
    }

    private sealed class Provider : ISymbolProvider
    {
        public TypeSymbol? Child { get; init; }

        public TypeSymbol? ResolveGlobal(string name) => null;

        // "extra" exists only in the provider; "hidden" refines a private member
        public TypeSymbol? ResolveMember(TypeSymbol owner, string memberName, MemberSymbol? declared) =>
            owner.Name == "Root" && memberName is "extra" or "hidden" ? Child : null;

        public bool TreatsKeysAsMembers(TypeSymbol owner) => owner.Name is "Root" or "Plain";
    }

    private static ReplEnvironment WithProvider()
    {
        var setup = C.Repl();
        var cell = Check(setup, "class Child { size = 1 }\nclass Root { private hidden: object = {}; open = 1 }\nclass Plain { private secret = 1 }");
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        TypeSymbol Instance(string name) => cell.Declarations.Single(d => d.Name == name).Type.InstanceType!;
        var repl = new ReplEnvironment(C.Universe, null, new Provider { Child = Instance("Child") });
        repl.DefineGlobal("root", Instance("Root"));
        repl.DefineGlobal("plain", Instance("Plain"));
        return repl;
    }

    [Theory]
    [InlineData("root.extra = null as any;", "TS2540")]
    [InlineData("root[\"extra\"] = null as any;", "TS2540")]
    [InlineData("root.hidden;", "TS2341")]
    [InlineData("root[\"hidden\"];", "TS2341")]
    [InlineData("root[\"hidden\"] = null as any;", "TS2341")]
    [InlineData("plain[\"secret\"];", "TS2341")]
    [InlineData("root[\"nothing\"];", "TS2339")]
    [InlineData("root[\"nothing\"] = 1;", "TS2339")]
    public void Provider_members_and_literal_keys_follow_member_rules(string source, string code) => Fails(WithProvider(), source, code);

    [Fact]
    public void Provider_members_read_through_either_syntax()
    {
        Clean(WithProvider(), "const a: number = root.extra.size; const b: number = root[\"extra\"].size; root[\"open\"] = 2;");
    }

    private sealed class Tracked : TypeScriptExtension
    {
        public override ClassInstrumentation? Instrument(TypeSymbol cls) => new() { TracksActivations = true };
    }

    // runs the source with host functions that write what they are told to a log
    private static string Trace(string source)
    {
        var universe = new TypeUniverse(new Tracked());
        var repl = new ReplEnvironment(universe);
        repl.DeclareHost("declare function log(text: string): void; declare function done(): string;");
        var cell = Check(repl, source + "\ndone()");
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });

        var log = new List<string>();
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false });
        var realm = engine.MainRealm;
        void Define(string name, HostFunction body) =>
            realm.DefineData(realm.Global, name, JsValue.FromObject(realm.NewFunction(name, 2, body)), JsAttributes.Writable | JsAttributes.Configurable);
        LoweringRuntime.Install(realm);
        var next = 0;
        Define(LoweringHooks.EnterName, (_, a) =>
        {
            log.Add($"enter{++next} {(a.Length > 1 ? a[1].AsString : "-")}");
            return JsValue.FromNumber(next);
        });
        Define(LoweringHooks.LeaveName, (_, a) => { log.Add($"leave{a[0].AsNumber}"); return default; });
        Define(LoweringHooks.ReturnName, (_, a) => { log.Add($"return{a[0].AsNumber} {engine.ToDisplayString(a[1])}"); return a[1]; });
        Define(LoweringHooks.ThrowName, (_, a) => { log.Add($"throw{a[0].AsNumber} args={a.Length}"); return default; });
        Define(LoweringHooks.SuspendName, (_, a) => a[1]);
        Define(LoweringHooks.ResumeName, (_, a) => a[1]);
        Define(LoweringHooks.ReenterName, (_, _) => default);
        Define("log", (_, a) => { log.Add(a[0].AsString); return default; });
        Define("done", (_, _) => JsValue.FromString(string.Join("; ", log)));
        var token = TestContext.Current.CancellationToken;
        return engine.ToDisplayString(engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, token), token));
    }

    [Fact]
    public void Public_methods_report_their_name_their_returns_and_escaping_errors()
    {
        var trace = Trace("""
            class Job {
              run(): number { try { return 1; } finally { return 2; } }
              fail(): void { try { throw new Error("x"); } finally { log("own finally"); } }
              caught(): void { try { throw new Error("x"); } catch { log("own catch"); } }
              private secret(): void {}
              poke(): void { this.secret(); }
            }
            const job = new Job();
            job.run();
            try { job.fail(); } catch (e) { log((e as Error).message); }
            job.caught();
            job.poke();
            """);
        Assert.Contains("enter1 run; return1 1; return1 2; leave1", trace);
        Assert.Contains("enter2 fail; own finally; throw2 args=1; leave2; x", trace);
        Assert.Contains("enter3 caught; own catch; leave3", trace);
        Assert.Contains("enter4 poke; enter5 -; leave5; leave4", trace);
    }

    [Fact]
    public void A_universe_lists_its_built_in_value_names_and_makes_instance_views()
    {
        var universe = new TypeUniverse(SampleExtension.Instance);
        Assert.Contains("Math", universe.BuiltInValueNames);
        Assert.Contains("print", universe.BuiltInValueNames);
        Assert.DoesNotContain("transient", universe.BuiltInValueNames);
        Assert.DoesNotContain("document", universe.BuiltInValueNames);

        var repl = new ReplEnvironment(universe);
        var cell = Check(repl, "class Box<T> { v!: T }\nconst b = new Box<number>();\nlet n = 1;");
        repl.Commit(cell);
        Assert.True(repl.IsConstant("b"));
        Assert.False(repl.IsConstant("n"));
        Assert.False(repl.IsConstant("missing"));

        var type = repl.Bindings["b"];
        var view = universe.Store.InstanceView(type);
        Assert.NotSame(type, view);
        Assert.Same(type.Declaration, view.Declaration);
        Assert.Equal(type.TypeArguments, view.TypeArguments);
    }
}
