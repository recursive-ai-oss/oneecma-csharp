using System.Runtime.CompilerServices;
using System.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>A universe that lives as long as a server does must let go of the types of module versions nobody refers to.</summary>
public sealed class TypeStoreMemoryTests(ITestOutputHelper output)
{
    private const int ModuleCount = 50;

    private static string Module(int i, int version)
    {
        var text = new StringBuilder();
        if (i > 0)
        {
            text.Append($"import {{ Base{i - 1}, Mood{i - 1} }} from './m{i - 1}';\nexport const before: [Base{i - 1}, Mood{i - 1}] = [new Base{i - 1}(), Mood{i - 1}.Calm];\n");
        }

        return text.Append($$"""
            export enum Mood{{i}} { Calm, Busy, Extra{{version}} }
            export interface Named{{i}} { name: string; tag{{version}}?: number }
            export type Tagged{{i}} = Named{{i}} | null;
            export type Pair{{i}}<T> = [T, T] | { left: T; right: T };
            export type Tree{{i}}<T> = T | Tree{{i}}<T>[];
            export class Base{{i}} {
              n = 0;
              add(): this { this.n += 1; return this; }
              mood(): Mood{{i}} { let m = Mood{{i}}.Calm; m = Mood{{i}}.Busy; return m; }
              list(): Named{{i}}[] { return [{ name: "a" }]; }
              step(): number { return {{version}}; }
              async later(): Promise<Pair{{i}}<Named{{i}}>> { const x = this.list()[0]; return [x, x]; }
              tree(): Tree{{i}}<Named{{i}}> { return [this.list()[0]]; }
            }
            export const key: keyof Base{{i}} = 'n';
            export const partial: Partial<Named{{i}}> = {};
            export const required: Required<Named{{i}}> | Readonly<Named{{i}}> | null = null;
            export const picked: Pick<Base{{i}}, 'n' | 'step'> | Omit<Base{{i}}, 'n'> | null = null;
            export const byMood: Partial<Record<Mood{{i}}, Named{{i}}[]>> = {};
            export const none: Exclude<Tagged{{i}}, Named{{i}}> = null;
            export const made: ReturnType<() => Named{{i}}> | Awaited<Promise<Base{{i}}>> | NonNullable<Tagged{{i}}> = new Base{{i}}();
            export const mixed: Array<Base{{i}} | Named{{i}}> = [new Base{{i}}(), { name: 'b' }];
            export const chain = new Base{{i}}().add().add();
            export const route: `m{{i}}-${string}` = 'm{{i}}-x';
            export function both<T extends Named{{i}}>(value: T): T & { seen: true } { return { ...value, seen: true }; }
            export const seen = both({ name: 'c', more: 1 });
            const wrong: Named{{i}} = 1;

            """).ToString();
    }

    private static ProgramResult Check(TypeUniverse universe, int version)
    {
        var files = new Dictionary<string, string>();
        for (int i = 0; i < ModuleCount; i++)
        {
            files[$"m{i}.ts"] = Module(i, version);
        }

        var result = ProgramChecker.Check(universe, new InMemoryModuleSources(files), files.Keys, cancellationToken: TestContext.Current.CancellationToken);
        // the one mistake each module has, so the run shows that checking still answers as it did
        Assert.Equal(ModuleCount, result.Diagnostics.Count);
        Assert.All(result.Diagnostics, d => Assert.Equal("TS2322", d.Diagnostic.Code));
        return result;
    }

    // not inlined: the caller must hold nothing of the version it watches
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Module, WeakReference Type) CheckAndWatch(TypeUniverse universe, int version)
    {
        var module = Check(universe, version).Modules["m7.ts"];
        return (new WeakReference(module.Checker), new WeakReference(module.ExportedTypes["Base7"]));
    }

    private static void Collect(TypeUniverse universe)
    {
        static void Full()
        {
            for (int i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            GC.Collect();
        }

        Full();
        // the store drops dead entries as the next hold ends
        universe.EnterScope().Dispose();
        Full();
    }

    [Fact]
    public void Replaced_versions_of_modules_are_collected_and_memory_stays_flat()
    {
        var universe = new TypeUniverse();
        var first = CheckAndWatch(universe, 0);
        for (int version = 1; version < 10; version++)
        {
            CheckAndWatch(universe, version);
        }

        Collect(universe);
        long early = GC.GetTotalMemory(forceFullCollection: true);
        int entries = universe.Store.CacheEntries;
        for (int version = 10; version < 35; version++)
        {
            CheckAndWatch(universe, version);
        }

        Collect(universe);
        long late = GC.GetTotalMemory(forceFullCollection: true);
        output.WriteLine($"after 10 versions {early:N0} bytes and {entries} entries, after 35 {late:N0} bytes and {universe.Store.CacheEntries} entries");

        Assert.False(first.Module.IsAlive, "the first version's checked program is still held");
        Assert.False(first.Type.IsAlive, "the first version's class type is still held");
        // what may still be added is the short literal types of each new number and name a version brings, a few hundred bytes each
        Assert.InRange(universe.Store.CacheEntries, 0, entries + (8 * 25));
        Assert.InRange(late - early, long.MinValue, 1_000_000);
        GC.KeepAlive(universe);
    }

    [Fact]
    public void A_type_something_still_holds_stays_the_one_type_across_collections()
    {
        var universe = new TypeUniverse();
        var repl = new ReplEnvironment(universe);
        CellResult Cell(string source)
        {
            var result = repl.CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + source);
            repl.Commit(result);
            return result;
        }

        var declared = Cell("""
            enum Mood { Calm, Busy }
            class Chain { n = 0; add(): this { this.n += 1; return this; } }
            interface Named { name: string }
            type Box<T> = { value: T } | null;
            let calm = Mood.Calm;
            const chain = new Chain();
            const boxes: Box<Named>[] = [];
            const pair: [Named, 'left' | 'right'] = [{ name: 'a' }, 'left'];
            const long: 'a text too long for the store to keep it for good, so that only its holder does' = 'a text too long for the store to keep it for good, so that only its holder does';
            """);
        TypeSymbol TypeOf(CellResult result, string name) => result.Declarations.Single(d => d.Name == name).Type;
        var held = declared.Declarations.Where(d => d.Keyword == "const").ToDictionary(d => d.Name, d => (d.Type, Text: d.Type.ToString()));
        const string Use = """
            calm = Mood.Busy;
            const two: Chain = chain.add().add();
            const again: Box<Named>[] = boxes;
            const side: [Named, 'left' | 'right'] = pair;
            const same: typeof long = long;
            const wide = calm;
            """;
        var before = Cell(Use);
        Collect(universe);
        Check(universe, 1);
        Collect(universe);
        var after = repl.CheckCell(Use.Replace("const ", "const x", StringComparison.Ordinal), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(after.Success, string.Join("\n", after.Diagnostics));
        Assert.Same(TypeOf(before, "again"), TypeOf(after, "xagain"));
        Assert.Same(TypeOf(before, "side"), TypeOf(after, "xside"));
        Assert.Same(TypeOf(before, "same"), TypeOf(after, "xsame"));
        Assert.Equal(TypeOf(before, "wide").ToString(), TypeOf(after, "xwide").ToString());
        Assert.All(held.Values, type => Assert.Equal(type.Text, type.Type.ToString()));
        Assert.False(repl.CheckCell("calm = 'x'; const no: Chain = 1;", cancellationToken: TestContext.Current.CancellationToken).Success);
    }

    [Fact]
    public async Task Held_types_are_read_while_another_thread_checks_and_collects()
    {
        var universe = new TypeUniverse();
        var held = Check(universe, 0);
        static string Describe(ProgramResult program)
        {
            var text = new StringBuilder();
            foreach (var module in program.Modules.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Value))
            {
                foreach (var type in module.ExportedValues.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => v.Value))
                {
                    text.Append(type).Append(';');
                    foreach (var member in type.Members.Values)
                    {
                        text.Append(member.Name).Append(':').Append(member.Type).Append(',');
                        foreach (var signature in member.Type.CallSignatures)
                        {
                            text.Append(signature.ReturnType).Append(',');
                        }
                    }
                }
            }

            return text.ToString();
        }

        var token = TestContext.Current.CancellationToken;
        using var started = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            started.Set();
            for (int version = 1; version <= 6; version++)
            {
                Check(universe, version);
                Collect(universe);
            }
        }, token);
        started.Wait(token);
        // the first read builds what is left to build, the later ones run beside the checks and the clean-up
        string expected = Describe(held);
        int reads = 1;
        while (!writer.IsCompleted)
        {
            Assert.Equal(expected, Describe(held));
            reads++;
        }

        await writer;
        Assert.Equal(expected, Describe(held));
        output.WriteLine($"{reads} reads");
    }
}
