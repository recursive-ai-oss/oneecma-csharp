using System.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Schema;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Types are read from any thread, also while their universe is checking.</summary>
public sealed class ThreadingTests
{
    private const string Declarations = """
        interface Leaf { name: string; kids: Leaf[]; tag?: "a" | "b" }
        type Tree<T> = { value: T; left?: Tree<T> };
        class Box<T> {
            constructor(public value: T) {}
            map<U>(f: (v: T) => U) { return new Box(f(this.value)); }
            twice() { return [this.value, this.value] as const; }
            get when() { return new Date(); }
        }
        type Names<T> = { [K in keyof T]: T[K] extends string ? K : never };
        function pick<T>(v: T): T extends string ? Names<Leaf> : T[] { return null as any; }
        const box = new Box(1).map(n => [n, "x"]);
        const tree: Tree<number> = { value: 1 };
        const pair = ["a", 1] as const;
        const lists = new Map<string, Set<Promise<Leaf>>>();
        """;

    private static readonly string[] Library =
        ["Array", "Promise", "Map", "Set", "String", "Number", "Date", "RegExp", "Function", "Object", "Uint8Array", "Error", "WeakRef", "DataView"];

    private static (TypeUniverse Universe, ReplEnvironment Repl) Fresh()
    {
        var universe = new TypeUniverse();
        var repl = new ReplEnvironment(universe);
        var cell = repl.CheckCell(Declarations, "shared.ts", TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        repl.Commit(cell);
        return (universe, repl);
    }

    private static string Render(TypeSymbol type)
    {
        var text = new StringBuilder();
        text.AppendLine(type.ToString()).AppendLine(type.Describe(60));
        foreach (var member in type.Members.Values)
        {
            var t = member.Type;
            text.Append(member.Signature()).Append(" | ").Append(t.ArrayElementType);
            foreach (var signature in t.CallSignatures)
            {
                var result = signature.ReturnType;
                text.Append(" -> ").Append(result).Append(' ').Append(result.Members.Count);
                foreach (var inner in result.Members.Values.Take(5))
                {
                    text.Append(", ").Append(inner.Signature());
                }
            }

            text.AppendLine();
        }

        foreach (var signature in type.CallSignatures)
        {
            text.AppendLine(signature.ToString());
        }

        return text.ToString();
    }

    private static List<Func<string>> Reads(TypeUniverse universe, ReplEnvironment repl)
    {
        var bindings = repl.Bindings;
        var types = repl.TypeBindings;
        var reads = new List<Func<string>>();
        foreach (string name in Library)
        {
            var type = universe.GlobalType(name)!;
            reads.Add(() => Render(type));
        }

        foreach (string name in (string[])["box", "tree", "pair", "lists", "pick", "Box"])
        {
            var type = bindings[name];
            reads.Add(() => Render(type) + type.ArrayElementType);
        }

        var leaf = types["Leaf"];
        reads.Add(() => Render(leaf) + JsonSchema.From(leaf).ToJsonString());
        return reads;
    }

    [Fact]
    public async Task Threads_reading_unbuilt_types_agree_with_one_thread_while_the_host_declares_and_checks()
    {
        var alone = Fresh();
        string[] expected = [.. Reads(alone.Universe, alone.Repl).Select(read => read())];

        for (int round = 0; round < 4; round++)
        {
            var (universe, repl) = Fresh();
            var reads = Reads(universe, repl);
            using var done = new CancellationTokenSource();

            var writer = Task.Factory.StartNew(
                () =>
                {
                    var other = new ReplEnvironment(universe);
                    for (int i = 0; i < 3 || (!done.IsCancellationRequested && i < 200); i++)
                    {
                        repl.DeclareHost($"interface H{i} {{ at: Date; all: Map<string, H{i}[]>; of: \"v{i}\" | {i} }} declare function h{i}(x: H{i}): Promise<Uint8Array>;");
                        repl.DefineData($"d{i}", new Dictionary<string, object?> { ["id"] = i, ["tags"] = new List<object?> { "a", i } });
                        repl.DefineGlobal($"g{i}", universe.GlobalType("WeakMap")!);
                        universe.DefineGlobal($"u{i}", universe.String);
                        var cell = other.CheckCell($"new Map<string, number[]>().get('k{i}')?.map(x => x.toFixed()); [new Date(), /x/.exec('x')?.index]", cancellationToken: done.Token is { IsCancellationRequested: false } ? TestContext.Current.CancellationToken : default);
                        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
                        _ = repl.Bindings.Count + repl.TypeBindings.Count;
                    }
                },
                TaskCreationOptions.LongRunning);

            var readers = Enumerable.Range(0, 8).Select(thread => Task.Factory.StartNew(
                () =>
                {
                    for (int i = 0; i < reads.Count; i++)
                    {
                        // pairs of threads start at the same type, so that they race to build it
                        int at = (i + (thread / 2 * 5)) % reads.Count;
                        Assert.Equal(expected[at], reads[at]());
                    }
                },
                TaskCreationOptions.LongRunning)).ToArray();

            await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
            done.Cancel();
            await writer.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void Only_a_first_read_waits_for_the_thread_that_holds_the_scope()
    {
        var universe = new TypeUniverse();
        var built = universe.GlobalType("Date")!;
        int members = built.Members.Count;
        var unbuilt = universe.GlobalType("Map")!;

        var waiting = new Thread(() => _ = unbuilt.Members.Count);
        using (universe.EnterScope())
        {
            OnAnotherThread(() => Assert.Equal(members, built.Members.Count));
            waiting.Start();
            Assert.False(waiting.Join(TimeSpan.FromMilliseconds(200)));
        }

        Assert.True(waiting.Join(TimeSpan.FromSeconds(30)));
        Assert.NotEmpty(unbuilt.Members);
    }

    [Fact]
    public void A_callback_reads_types_on_whichever_thread_it_arrives()
    {
        var provider = new ReadingProvider();
        var universe = new TypeUniverse();
        var repl = new ReplEnvironment(universe, symbols: provider);
        var declared = repl.CheckCell("class Root { n = 1; at() { return new Date(); } } const root = new Root();", cancellationToken: TestContext.Current.CancellationToken);
        repl.Commit(declared);

        int caller = Environment.CurrentManagedThreadId;
        Assert.True(repl.CheckCell("root.n", cancellationToken: TestContext.Current.CancellationToken).Success);
        Assert.Contains(caller, provider.Threads);

        // deeply nested source is checked on another thread, which holds the scope
        provider.Threads.Clear();
        var deep = repl.CheckCell(new string('(', 200) + "root.at()" + new string(')', 200), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(deep.Success, string.Join("\n", deep.Diagnostics));
        Assert.DoesNotContain(caller, provider.Threads);
        Assert.NotEmpty(provider.Threads);
    }

    [Fact]
    public void Deep_work_under_a_held_scope_does_not_wait_for_its_own_caller() => OnAnotherThread(() =>
    {
        object? value = 1;
        for (int i = 0; i < 20_000; i++)
        {
            value = new Dictionary<string, object?> { ["a"] = value };
        }

        var universe = new TypeUniverse();
        var repl = new ReplEnvironment(universe);
        using (universe.EnterScope())
        {
            var type = repl.DefineData("deep", value);
            try
            {
                JsonSchema.From(type);
            }
            catch (NotSupportedException)
            {
            }
        }

        // and the lock is free again
        OnAnotherThread(() => Assert.NotNull(universe.GlobalType("Date")));
    });

    [Fact]
    public void The_primitive_types_are_not_the_interfaces_of_the_same_names()
    {
        var universe = new TypeUniverse();
        Assert.Equal(
            "string number boolean bigint symbol undefined null void never unknown object",
            string.Join(' ', universe.String, universe.Number, universe.Boolean, universe.BigInt, universe.Symbol, universe.Undefined, universe.Null, universe.Void, universe.Never, universe.Unknown, universe.NonPrimitive));
        Assert.Equal(TypeKind.Number, universe.Number.Kind);
        Assert.Equal(TypeKind.Interface, universe.GlobalType("Number")!.Kind);

        var repl = new ReplEnvironment(universe);
        repl.DefineGlobal("n", universe.Number);
        Assert.True(repl.CheckCell("const m: number = n + 1;", cancellationToken: TestContext.Current.CancellationToken).Success);
    }

    private static void OnAnotherThread(Action work)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(100)), "no end");
        Assert.True(failure is null, failure?.ToString());
    }

    private sealed class ReadingProvider : ISymbolProvider
    {
        public HashSet<int> Threads { get; } = [];

        public TypeSymbol? ResolveGlobal(string name) => null;

        public TypeSymbol? ResolveMember(TypeSymbol owner, string memberName, MemberSymbol? declared)
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            Assert.NotEmpty(owner.Describe());
            Assert.NotNull(declared?.Type.ToString());
            return null;
        }
    }
}
