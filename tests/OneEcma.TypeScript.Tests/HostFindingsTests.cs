using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>False errors a host of the checker met, and the parts of the public API that decide what runs and what is shared.</summary>
public class HostFindingsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static List<string> Errors(TypeUniverse universe, string source) =>
        new ReplEnvironment(universe).CheckCell(source, cancellationToken: Token).Diagnostics.Select(d => d.Code + ": " + d.Message).ToList();

    [Theory]
    [InlineData("Function(\"return 1\")()")]
    [InlineData("new Function(\"return 1\")()")]
    [InlineData("const f = Function(\"a\", \"return a\"); f(1)")]
    [InlineData("const f = new Function(\"a\", \"return a\"); f?.(1)")]
    public void What_the_Function_constructor_returns_can_be_called(string source)
    {
        Assert.Empty(Errors(new TypeUniverse(), source));
        new TypeScriptRunner(new TypeScriptRunnerOptions { TypeCheck = TypeCheckMode.Require }).RunScript(source, cancellationToken: Token);
    }

    [Theory]
    [InlineData("type R = { ok: true; value: number } | { ok: false; error: string };\ndeclare const r: R;\nr.value;", "value")]
    [InlineData("type R = { ok: true; value: number } | { ok: false; error: string };\ndeclare const r: R;\nr.error = \"\";", "error")]
    [InlineData("declare const r: { value: number } | { other: string };\nr[\"value\"]; r.value;", "value")]
    [InlineData("{ const total = 1; }\ntotal;", "total")]
    [InlineData("interface total { a: number }\ntotal;", "total")]
    public void A_suggestion_never_repeats_the_name_that_was_written(string source, string name)
    {
        var errors = Errors(new TypeUniverse(), source);
        Assert.NotEmpty(errors);
        Assert.DoesNotContain(errors, e => e.Contains($"Did you mean '{name}'", StringComparison.Ordinal));
    }

    public static TheoryData<string> TypedArrays() =>
        ["Int8", "Uint8", "Uint8Clamped", "Int16", "Uint16", "Int32", "Uint32", "Float16", "Float32", "Float64", "BigInt64", "BigUint64"];

    [Theory]
    [MemberData(nameof(TypedArrays))]
    public void A_typed_array_over_any_buffer_prints_without_the_argument(string kind)
    {
        string name = kind + "Array";
        var universe = new TypeUniverse();
        var cell = new ReplEnvironment(universe).CheckCell(
            $"declare const plain: {name};\nconst list = [plain];\ndeclare const shared: {name}<SharedArrayBuffer>;\nconst made = new {name}(1);\n"
            + $"const bad: number = plain;\ninterface Box {{ data: {name}; own: {name}<ArrayBuffer> }}", cancellationToken: Token);
        Assert.Contains($"Type '{name}' is not assignable", Assert.Single(cell.Diagnostics).Message);
        var good = new ReplEnvironment(universe).CheckCell(
            $"declare const plain: {name};\nconst list = [plain];\ndeclare const shared: {name}<SharedArrayBuffer>;\nconst made = new {name}(1);\ninterface Box {{ data: {name}; own: {name}<ArrayBuffer> }}",
            cancellationToken: Token);
        string Printed(string binding) => good.Declarations.Single(d => d.Name == binding).Type.ToString();
        using (universe.EnterScope())
        {
            Assert.Equal(name, Printed("plain"));
            Assert.Equal(name + "[]", Printed("list"));
            Assert.Equal(name + "<SharedArrayBuffer>", Printed("shared"));
            Assert.Equal(name + "<ArrayBuffer>", Printed("made"));
            var box = good.Declarations.Single(d => d.Name == "Box").Type;
            Assert.Equal(name, RecursiveAI.OneEcma.TypeScript.Types.TypePrinter.Print(universe.Store.FindProperty(box, "data")!.Type));
        }
    }

    private static readonly Dictionary<string, string> Shared = new()
    {
        ["c.ts"] = "export class C { private secret = 1 }\nexport enum E { A, B }",
        ["a.ts"] = "import { C, E } from './c'\nexport const a = new C(); export const ea: E = E.A",
        ["b.ts"] = "import { C, E } from './c'\nexport const b = new C(); export const eb: E = E.B",
        ["d.ts"] = "import { b, eb } from './b'\nexport const d = b; export const ed = eb",
    };

    private const string UsesBoth = "import { d, ed } from './d'\nimport { C, E } from './c'\nimport { a } from './a'\nconst x: C = d; const y: C = a; const e: E = ed";

    [Fact]
    public void Results_that_share_a_dependency_do_not_make_two_copies_of_its_types()
    {
        var universe = new TypeUniverse();
        var host = new Checking.InMemoryModuleSources(Shared);
        var repl = new ReplEnvironment(universe, host);
        foreach (string entry in (string[])["a.ts", "d.ts"])
        {
            var result = ProgramChecker.Check(universe, host, [entry], cancellationToken: Token);
            Assert.Empty(result.Diagnostics);
            repl.AddCheckedModules(result);
        }

        Assert.Empty(repl.CheckCell(UsesBoth, cancellationToken: Token).Diagnostics);
    }

    [Fact]
    public void Scripts_that_import_through_a_shared_module_see_one_class()
    {
        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { TypeCheck = TypeCheckMode.Require, Modules = new Checking.InMemoryModuleSources(Shared) });
        runner.RunScript("import { a } from './a'\na", cancellationToken: Token);
        runner.RunScript(UsesBoth.Replace("import { a } from './a'\n", "", StringComparison.Ordinal).Replace("const y: C = a; ", "", StringComparison.Ordinal), "two.ts", Token);
    }

    [Fact]
    public void Modules_of_another_universe_are_refused()
    {
        var host = new Checking.InMemoryModuleSources(Shared);
        var foreign = ProgramChecker.Check(new TypeUniverse(), host, ["a.ts"], cancellationToken: Token);
        var repl = new ReplEnvironment(new TypeUniverse(), host);
        Assert.Throws<ArgumentException>(() => repl.AddCheckedModules(foreign));
        Assert.Throws<ArgumentException>(() => repl.UseCheckedModules(foreign));
    }

    private sealed class Rejects(string code) : TypeScriptExtension
    {
        public override ExtensionDiagnostic? RejectFeature(LanguageFeature feature, string construct, SourceSpan span) =>
            feature == LanguageFeature.InferType ? new ExtensionDiagnostic(code, "not here") : null;
    }

    [Theory]
    [InlineData("HOST1")]
    [InlineData("TS9002")]
    [InlineData("TS9003")]
    [InlineData("TS9004")]
    [InlineData("TS9005")]
    public void A_rejected_feature_stops_the_run_whatever_its_code(string code)
    {
        const string source = "type Item<T> = T extends (infer U)[] ? U : T\nexport const two = 2";
        var extension = new Rejects(code);
        var files = new Dictionary<string, string> { ["m.ts"] = source };
        var options = new TypeScriptRunnerOptions { Extension = extension, Modules = new Checking.InMemoryModuleSources(files) };
        Assert.Throws<TypeScriptException>(() => new TypeScriptRunner(options).RunScript(source, cancellationToken: Token));
        Assert.Throws<TypeScriptException>(() => new TypeScriptRunner(options).RunModule("m.ts", Token));
        var module = ProgramChecker.Check(new TypeUniverse(extension), options.Modules, ["m.ts"], cancellationToken: Token).Modules["m.ts"];
        Assert.Throws<InvalidOperationException>(() => TsLowering.LowerModule(module, new LoweringOptions { EnforceAccess = false, AllowTypeErrors = true }));
    }

    [Theory]
    [InlineData("console.log('hi')", "console")]
    [InlineData("setTimeout(() => {}, 1)", "setTimeout")]
    [InlineData("queueMicrotask(() => {})", "queueMicrotask")]
    [InlineData("structuredClone(1)", "structuredClone")]
    public void A_global_the_engine_lacks_is_not_declared(string source, string name)
    {
        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { TypeCheck = TypeCheckMode.Require });
        var refused = Assert.Throws<TypeScriptException>(() => runner.RunScript(source, cancellationToken: Token));
        Assert.Contains($"Cannot find name '{name}'", refused.Message);
    }

    [Fact]
    public void Every_value_the_library_declares_exists_on_the_engine()
    {
        var engine = new ScriptEngine();
        var missing = new TypeUniverse().BuiltInValueNames.Concat(["Intl", "Temporal"])
            .Where(name => name != "undefined" && engine.Evaluate($"typeof {name}", cancellationToken: Token).ToString() == "undefined");
        Assert.Empty(missing);
    }
}
