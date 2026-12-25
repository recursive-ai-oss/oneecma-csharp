using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Short sources whose types grow without end are checked in bounded memory, most of them ending at a fixed count.</summary>
public class UnboundedGrowthTests
{
    private static readonly Dictionary<string, string> Sources = new()
    {
        ["returns"] = "type R<T> = () => R<T|R<T>>; declare const x: R<1>; const y: R<2> = x;",
        ["return-type"] = "type R<T> = () => ReturnType<R<T|R<T>>>; declare const x: R<1>; const y: R<2> = x;",
        ["awaited"] = "type R<T> = () => Awaited<ReturnType<R<T|R<T>>>>; declare const x: R<1>; const y: R<2> = x; const z: string = x;",
        ["instance-type"] = "type R<T> = InstanceType<new () => R<T|R<T>>>; declare const x: R<1>; const y: R<2> = x;",
        ["parameters"] = "type F<T>=(x:F<T[]>)=>F<[T]>; declare const a: F<1>; declare let b: F<2>; b = a;",
        ["two-parameters"] = "type F<T,U>=(x:F<T[],U[]>)=>F<[T],[U]>; declare const a: F<1,2>; declare let b: F<2,3>; b = a;",
        ["intersection"] = "type N<T, C extends any[]> = C['length'] extends 40 ? T : N<T & ({a:C}|{b:C}), [...C,1]>; const x: N<{}, []> = 1;",
        ["mapped"] = "type DP<T> = { [K in keyof T]?: DP<T[K]> }; interface I<T> { a: I<T[]>, b: I<[T]> } const x: DP<I<1>> = {a:{b:{a:{}}}}; declare const y: DP<I<2>>; const z: DP<I<1>> = y;",
        ["tuples"] = "type B<N extends any[]> = N['length'] extends 40 ? 1 : B<[...N,1]> | B<[...N,2]>; const x: B<[]> = 2;",
        // the constraints lead a property lookup back to where it was, along two ways at every step
        ["constraints"] = "function f<T extends U & V, U extends T & V, V extends T & U>(a: T) { a.x }",
        ["method-constraint"] = "interface R<T> {m<U extends Extract<(R<T&{b:1}>)['m'], object>>(u: U): U} declare const x: R<1>; const y: R<2> = x;",
        ["return-of-itself"] = "type R<T> = () => ReturnType<() => ReturnType<R<T|'x'>>>; declare const x: R<1>; const y: R<2> = x;",
    };

    public static TheoryData<string> Names => new(Sources.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public void It_ends_in_bounded_memory_without_a_deadline(string name)
    {
        CellResult? cell = null;
        long allocated = 0;
        var universe = new TypeUniverse();
        var thread = new Thread(
            () =>
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                cell = new ReplEnvironment(universe).CheckCell(Sources[name], cancellationToken: TestContext.Current.CancellationToken);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            },
            8 << 20);
        thread.Start();
        thread.Join();

        Assert.DoesNotContain(cell!.Diagnostics, d => d.Code.StartsWith("OETS", StringComparison.Ordinal));
        if (name == "returns")
        {
            // nothing has to unfold it to the end, and tsc accepts it: only the names of its instances grew
            Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        }
        else
        {
            Assert.Contains(cell.Diagnostics, d => d.Code is "TS2589" or "TS2502" or "TS2456");
        }

        // what is allocated bounds what is held; without the counts these allocate from 1.5 GB up, or without end
        Assert.True(allocated < 1L << 30, $"{allocated >> 20} MB allocated");
    }
}
