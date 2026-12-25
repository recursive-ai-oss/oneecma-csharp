using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>After a check that a limit or the stack stopped, the next check on the same universe answers as a new one would.</summary>
public class RefusedCheckTests
{
    private static readonly Dictionary<string, string> Files = new()
    {
        ["pairs.ts"] =
            "export type Tree = { kids: Forest; tag: 'tree' };\n"
            + "export type Forest = Tree[] | Leaf;\n"
            + "export type Leaf = { tag: 'leaf'; up?: Tree };\n"
            + "export interface Node<T> { value: T; next?: Node<T> }\n"
            + "export class Base { id = 1 }\n"
            + "export class Item extends Base implements Node<string> { value = ''; next?: Node<string> }\n"
            + Chain("L", 400),
    };

    private static string Chain(string name, int length) =>
        string.Join('\n', Enumerable.Range(0, length).Select(i => $"export type {name}{i} = [{name}{i + 1}, Tree];")) + $"\nexport type {name}{length} = number;";

    private const string Probe =
        "import { Tree, Forest, Item, Base, L0 } from './pairs';\n"
        + "declare const t: Tree; const f: Forest = t.kids; const i = new Item(); const b: Base = i;\n"
        + "const wrong: string = i.id; const alsoWrong: Forest = 1; declare const deep: L0; const n: string = deep[1].tag;";

    private static CellResult CheckOn(int stackKb, ReplEnvironment environment, string source)
    {
        CellResult? result = null;
        Exception? failure = null;
        var cancellation = TestContext.Current.CancellationToken;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = environment.CheckCell(source, "cell.ts", typeCheck: true, allowReturn: false, keepWithErrors: true, cancellation);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        return result!;
    }

    private static string Said(CellResult cell) => string.Join("\n", cell.Diagnostics.Select(d => d.ToString()));

    private static ReplEnvironment Environment(TypeUniverse universe) => new(universe, new InMemoryModuleSources(Files));

    [Theory]
    // a limit
    [InlineData(16 * 1024, "import { Tree, L0 } from './pairs'; declare const x: L0; type G<T> = { a: T } extends infer V ? G<V> : never; const g: G<Tree> = 1;")]
    // too little stack
    [InlineData(192, "import { Tree, L0 } from './pairs'; declare const t: Tree; declare const x: L0; const s: string = x;")]
    // a union that would hold itself
    [InlineData(16 * 1024, "import { Tree } from './pairs'; type U<T> = T extends Tree ? U<T | 'x'> : T; const x: U<Tree> = 1;")]
    public void The_next_check_answers_as_a_new_universe_would(int stackKb, string refused)
    {
        var fresh = Said(CheckOn(16 * 1024, Environment(new TypeUniverse()), Probe));
        Assert.Contains("TS2322", fresh, StringComparison.Ordinal);

        var universe = new TypeUniverse();
        var environment = Environment(universe);
        var first = CheckOn(stackKb, environment, refused);
        Assert.False(first.Success);

        Assert.Equal(fresh, Said(CheckOn(16 * 1024, environment, Probe)));
        Assert.Equal(fresh, Said(CheckOn(16 * 1024, Environment(universe), Probe)));
    }

    [Fact]
    public void A_refused_cell_that_ran_leaves_its_names_without_types()
    {
        var environment = Environment(new TypeUniverse());
        var refused = CheckOn(16 * 1024, environment, "type A = { b: number }; const kept = 1; class C {} type G<T> = { a: T } extends infer V ? G<V> : never; const g: G<A> = 1;");
        Assert.False(refused.Success);
        environment.CommitAnyway(refused);

        var next = CheckOn(16 * 1024, environment, "const s: string = kept; const c = new C(); const a: A = 'anything';");
        Assert.True(next.Success, Said(next));
    }

    [Fact]
    public void Cancelled_anywhere_the_next_check_answers_as_a_new_universe_would()
    {
        var source = Probe + "\ntype W<T> = [T] | W<T>[]; declare const w: W<Tree>; const p: number = w;";
        var fresh = Said(CheckOn(16 * 1024, Environment(new TypeUniverse()), source));

        var universe = new TypeUniverse();
        var environment = Environment(universe);
        var points = 0;
        for (var at = 1; ; at += 1 + at / 4)
        {
            using var cancel = new CancellationTokenSource();
            var left = at;
            universe.Store.PollProbe = () =>
            {
                if (--left == 0)
                {
                    cancel.Cancel();
                }
            };
            var cancelled = false;
            try
            {
                environment.CheckCell(source, "cell.ts", cancel.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            finally
            {
                universe.Store.PollProbe = null;
            }

            if (!cancelled)
            {
                break;
            }

            points++;
            Assert.Equal(fresh, Said(CheckOn(16 * 1024, environment, source)));
        }

        Assert.True(points > 20, $"only {points} points");
    }
}
