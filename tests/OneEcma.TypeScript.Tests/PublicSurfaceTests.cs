using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using Es = RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Promises of the public surface that the compiler does not check: reserved names and who may enter a universe's lock.</summary>
public class PublicSurfaceTests
{
    // between them these reach every place where lowering makes up a name of its own
    private const string Module = """
        import dflt, { named } from './lib';
        import * as space from './lib';
        function mark(target: any, context?: any) { return target; }
        declare function ask<T>(prompt: string): string;
        @mark class Decorated { @mark field = 1; @mark method() {} @mark static other() {} accessor plain = 2; accessor #hidden = 3 }
        export class Tracked {
            stored = 1;
            run(x: any, k: string) { x.a; x[k] = 1; x[k + k] = 2; delete x.b; (x as Decorated).field++; return () => this.stored; }
            async wait(p: Promise<number>) { try { await p; } catch (e) { return e; } finally { this.stored = 2; } }
            *steps(q: number[]) { yield 1; yield* q; }
            async *more(q: AsyncIterable<number>) { for await (const n of q) { yield n; } yield* q; }
        }
        export enum Odd { None = 0 / 0, Top = 1 / 0, Bottom = -1 / 0 }
        namespace Shadow { export const Shadow = 1; export const twice = Shadow + Shadow; }
        class Parameters { constructor(public width: number) {} }
        export default class {}
        export const all = [dflt, named, space, ask<number>('a'), Shadow.twice];
        """;

    private const string Cell = """
        import dflt, * as space from './lib';
        import other, { named } from './lib';
        ask<number>('a');
        """;

    private const string Lib = "export default 1; export const named = 2;";

    private sealed class Instrumented : TypeScriptExtension
    {
        public override ClassInstrumentation? Instrument(Types.TypeSymbol cls) =>
            cls.Declaration?.Name == "Tracked" ? new() { TracksActivations = true, HostStoredFields = (_, _) => true } : null;
    }

    [Fact]
    public void Every_name_lowering_makes_up_is_reserved()
    {
        var sources = new InMemoryModuleSources(new Dictionary<string, string> { ["main.ts"] = Module, ["lib.ts"] = Lib });
        var universe = new TypeUniverse(new Instrumented());
        ProgramResult program = ProgramChecker.Check(universe, sources, ["main.ts"], cancellationToken: TestContext.Current.CancellationToken);
        var repl = new ReplEnvironment(universe, sources);
        repl.DeclareHost("declare function ask<T>(prompt: string): string;");
        CellResult cell = repl.CheckCell(Cell, cancellationToken: TestContext.Current.CancellationToken);
        var options = new LoweringOptions { Modules = sources, AllowTypeErrors = true, EnforceAccess = true, CallSites = (_, _) => 1 };

        var made = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (lowered, source) in new[] { (TsLowering.LowerModule(program.Modules["main.ts"], options), Module), (TsLowering.LowerCell(cell, options), Cell) })
        {
            var written = Regex.Matches(source, @"[A-Za-z_$][\w$]*").Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
            foreach (string name in Names(lowered.Program).Where(n => !written.Contains(n)))
            {
                made.Add(name);
            }
        }

        Assert.All(made, name => Assert.True(LoweringHooks.IsReserved(name), $"lowering made up '{name}'"));

        // the corpus above really does reach the hooks
        Assert.Empty(new HashSet<string>
        {
            LoweringHooks.AccessGuardName, LoweringHooks.KeyGuardName, LoweringHooks.SiteWrapperName, LoweringHooks.DecorateName,
            LoweringHooks.DecoratedFieldName, LoweringHooks.EnterName, LoweringHooks.LeaveName, LoweringHooks.ReturnName,
            LoweringHooks.ThrowName, LoweringHooks.ReenterName, LoweringHooks.SuspendName, LoweringHooks.ResumeName,
            LoweringHooks.IterateName, LoweringHooks.FieldInitName,
        }.Except(made));
        Assert.False(LoweringHooks.IsReserved("__s"));
    }

    // a new helper is easy to add where the corpus does not go, so the source is read too
    [Fact]
    public void Lowering_spells_out_no_identifier_but_the_languages_own()
    {
        var literal = new Regex(@"(?:\bIdentifier|\bId|\bRt)\(\s*\$?""(?<name>[^""]*)""");
        var files = Directory.GetFiles(Path.Combine(Root(), "src", "RecursiveAI.OneEcma.TypeScript", "Lowering"), "Lowerer*.cs");
        Assert.NotEmpty(files);
        var names = files.SelectMany(f => literal.Matches(File.ReadAllText(f))).Select(m => m.Groups["name"].Value);
        Assert.All(names, name => Assert.Contains(name, new[] { "constructor", "default" }));
    }

    // Not the path of this file: a build with mapped source paths, as on GitHub, compiles in one that does not exist.
    private static string Root() => typeof(PublicSurfaceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoRoot").Value!;

    private static IEnumerable<string> Names(Es.Node root)
    {
        var pending = new Stack<object>([root]);
        while (pending.TryPop(out var item))
        {
            if (item is Es.Identifier id)
            {
                yield return id.Name;
            }
            else if (item is Es.PrivateIdentifier hidden)
            {
                yield return hidden.Name;
            }

            if (item is IEnumerable list)
            {
                foreach (var child in list.OfType<Es.Node>())
                {
                    pending.Push(child);
                }

                continue;
            }

            foreach (var property in item.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.Name != "HostData"))
            {
                if (property.GetValue(item) is { } value && value is Es.Node or IEnumerable and not string)
                {
                    pending.Push(value);
                }
            }
        }
    }

    private sealed class Entering : TypeScriptExtension
    {
        public TypeUniverse? Universe { get; set; }

        public List<int> Threads { get; } = [];

        public override ExtensionDiagnostic? RejectFeature(LanguageFeature feature, string construct, SourceSpan span)
        {
            if (Universe is { } universe)
            {
                using var scope = universe.EnterScope();
                Threads.Add(Environment.CurrentManagedThreadId);
            }

            return new ExtensionDiagnostic("HOST1", construct);
        }
    }

    // source nested this deeply is parsed on a helper thread, which must not be where the host is asked
    [Fact]
    public void A_rejection_of_deeply_nested_source_may_enter_the_scope_the_caller_holds()
    {
        var extension = new Entering();
        var universe = new TypeUniverse(extension);
        extension.Universe = universe;
        string source = "namespace N { export const x = " + new string('(', 200) + "1" + new string(')', 200) + "; }";
        int caller = 0;
        var codes = new List<string>();
        var thread = new Thread(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            using var scope = universe.EnterScope();
            codes.AddRange(Parser.Parse("deep.ts", source, extension).Diagnostics.Select(d => d.Code));
            codes.AddRange(new ReplEnvironment(universe).CheckCell(source).Diagnostics.Select(d => d.Code));
        }) { IsBackground = true };
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the parse waits for the lock its caller holds");
        Assert.Equal(["HOST1", "HOST1"], codes);
        Assert.Equal([caller, caller], extension.Threads);
    }
}
