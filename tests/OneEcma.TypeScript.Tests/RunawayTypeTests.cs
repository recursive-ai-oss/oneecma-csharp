using System.Diagnostics;
using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// Types that unfold without end end in the diagnostic users know, whatever stack the caller's thread has, and a cancelled
/// check stops promptly while it is unfolding them.
/// </summary>
public class RunawayTypeTests
{
    private static readonly Dictionary<string, string> Sources = new()
    {
        ["union"] = "type U<T> = T extends number ? U<T | 'x'> : T; const x: U<1> = 1;",
        ["union-first"] = "type U<T> = T extends number ? 'b' | U<'x' | T> : T; const x: U<1> = 1;",
        ["intersection"] = "type I<T> = T extends number ? I<T | 'x'> & { a: 1 } : T; const x: I<1> = 1;",
        ["mutual"] = "type A<T> = T extends number ? B<T | 'x'> | 'a' : T; type B<T> = T extends number ? A<T | 'y'> | 'b' : T; const x: A<1> = 1;",
        ["keyof"] = "type K<T> = T extends number ? keyof K<T | 'x'> : T; const x: K<1> = 1;",
        ["indexed"] = "type X<T> = T extends number ? X<T | 'x'>['a'] : T; const x: X<1> = 1;",
        ["mapped"] = "type M<T> = T extends number ? { [P in keyof M<T | 'x'>]: 1 } : T; const x: M<1> = 1;",
        ["template"] = "type P<T> = T extends number ? `a${P<T | 'x'>}` : T; const x: P<1> = 1;",
        ["infer"] = "type F<T> = T extends number ? (T extends infer V ? F<V | 'x'> : never) : T; const x: F<1> = 1;",
        ["default"] = "type D<T, V = D<T | 'x', number>> = T extends number ? V : T; declare const x: D<1>;",
        ["interface"] = "interface R<T> { n: R<T | 'x'>; m: R<T[]>; v: T } declare const r: R<1>; let q: R<2> = r;",
        ["tuple"] = "type L<T extends any[]> = T['length'] extends 100000 ? T : L<[...T, 1]>; const x: L<[]> = 1;",
        ["growing"] = "type G<T> = { a: T } extends infer V ? G<V> : never; const x: G<1> = 1;",
        ["text"] = "type S<T extends string> = T extends 'z' ? T : S<`${T}a`>; const x: S<''> = 1;",

        // no conditional type in the text: the way back to itself goes through an element or a built-in type
        ["element"] = "type R<T> = T | [R<T | 1>][0]; let x: R<0>;",
        ["element-of-element"] = "type R<T> = T | (R<T | 1>[])[number]; let x: R<0>;",
        ["tuple-of-tuple"] = "type R<T> = T | ([R<T | 1>])[][number][0]; let x: R<0>;",
        ["return-type"] = "type R<T> = T | ReturnType<() => R<T | 1>>; let x: R<0>;",
        ["instance-type"] = "type R<T> = T | InstanceType<new () => R<T | 1>>; let x: R<0>;",
        ["parameters"] = "type R<T> = T | Parameters<(a: R<T | 1>) => void>[0]; let x: R<0>;",
        ["constructor-parameters"] = "type R<T> = T | ConstructorParameters<new (a: R<T | 1>) => object>[0]; let x: R<0>;",
        ["this-parameter"] = "type R<T> = T | ThisParameterType<(this: R<T | 1>) => void>; let x: R<0>;",
        ["two-aliases"] = "type A<T> = T | [B<T | 1>][0]; type B<T> = T | [A<T | 2>][0]; let x: A<0>;",
        ["two-aliases-growing"] = "type A<T> = T | [B<[T]>][0]; type B<T> = T | [A<[T]>][0]; let x: A<0>; const y: string = x;",
        // each level is a type not seen before
        ["default-names-itself"] = "type D<T, U = D<T[]>> = { a: U }; declare const d: D<number>; const s: string = d.a.a.a;",
        ["default-conditional"] = "type D<T, U = T extends 1 ? D<[T]> : D<{a:T}>> = U; const x: D<1> = 1;",
        ["base-of-itself"] = "interface I<T> extends I<T[]> {} declare const i: I<1>; const s: string = i.a;",
        ["keyof-then-union"] = "type U<T> = T extends number ? keyof U<T | 'x'> : T; const x: U<1> = 1;",
        ["element-in-intersection"] = "type R<T> = T & [R<T | 1>][0]; let x: R<{ a: 1 }>;",
        ["element-growing"] = "type R<T> = T | [R<[T]>][0]; let x: R<0>; const y: string = x;",
    };

    // the way back to itself goes through an operator that is applied before the body exists: they end, in another diagnostic
    // or none, where TS2589 would be the better answer
    private static readonly HashSet<string> EndsAnyhow = ["indexed", "mapped"];

    public static TheoryData<string> Shapes => new(Sources.Keys);

    private static (CellResult? Result, Exception? Failure, TimeSpan Took) CheckOn(int stackMb, TypeUniverse universe, string source, TimeSpan? deadline)
    {
        CellResult? result = null;
        Exception? failure = null;
        var clock = Stopwatch.StartNew();
        var thread = new Thread(
            () =>
            {
                try
                {
                    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                    if (deadline is { } after)
                    {
                        cancel.CancelAfter(after);
                    }

                    result = new ReplEnvironment(universe).CheckCell(source, cancellationToken: cancel.Token);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            stackMb << 20);
        thread.Start();
        thread.Join();
        return (result, failure, clock.Elapsed);
    }

    [Theory]
    [InlineData("type F<T> = (x: F<T[]>) => F<[T]>; declare const a: F<1>; declare let b: F<2>; b = a;")]
    [InlineData("type N<T> = T extends {z:1} ? T : N<T & {[k:string]: T}>; const x: N<{}> = 1;")]
    [InlineData("type B<N extends any[]> = N['length'] extends 40 ? 1 : B<[...N,1]> | B<[...N,2]>; const x: B<[]> = 2;")]
    [InlineData("type N<T, C extends any[]> = C['length'] extends 40 ? T : N<T & ({a:C}|{b:C}), [...C,1]>; const x: N<{}, []> = 1;")]
    [InlineData("type DP<T> = { [K in keyof T]?: DP<T[K]> }; interface I<T> { a: I<T[]>, b: I<[T]> } const x: DP<I<1>> = {a:{b:{a:{}}}}; declare const y: DP<I<2>>; const z: DP<I<1>> = y;")]
    public void A_slow_type_stops_at_the_deadline(string source)
    {
        foreach (var stackMb in new[] { 1, 256 })
        {
            var (result, failure, took) = CheckOn(stackMb, new TypeUniverse(), source, TimeSpan.FromMilliseconds(500));
            // a fast machine may finish first: then it has an answer
            Assert.True(failure is OperationCanceledException || result is not null, failure?.ToString());
            Assert.True(took < TimeSpan.FromSeconds(5), $"took {took} on {stackMb} MB");
        }
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_type_that_unfolds_without_end_ends_in_a_diagnostic(string shape)
    {
        foreach (var stackMb in new[] { 1, 8, 256 })
        {
            foreach (var deadline in new TimeSpan?[] { null, TimeSpan.FromMilliseconds(500) })
            {
                var universe = new TypeUniverse();
                var (result, failure, took) = CheckOn(stackMb, universe, Sources[shape], deadline);
                TestContext.Current.TestOutputHelper!.WriteLine(
                    $"{shape} {stackMb} MB deadline {deadline}: {took.TotalMilliseconds:F0} ms {failure?.GetType().Name} {string.Join(" ", result?.Diagnostics.Select(d => d.Code) ?? [])}");
                if (failure is not null)
                {
                    Assert.True(deadline is not null && failure is OperationCanceledException, failure.ToString());
                }
                else if (shape == "default")
                {
                    // the default names itself with every argument written out, which is not circular: tsc accepts it
                    Assert.True(result!.Success, string.Join("\n", result.Diagnostics));
                }
                else if (!EndsAnyhow.Contains(shape))
                {
                    // some of the growing ones are types like any other, checked without unfolding them to the end; a default
                    // that leaves an argument of its own type out is refused where it does
                    var expected = shape is "interface" or "two-aliases-growing" or "element-growing" ? "TS2322"
                        : shape is "default-names-itself" or "default-conditional" ? "TS2314"
                        : "TS2589";
                    Assert.Contains(result!.Diagnostics, d => d.Code == "TS2589" || d.Code == expected);
                }

                Assert.True(took < TimeSpan.FromSeconds(deadline is null ? 20 : 5), $"{shape} took {took} on {stackMb} MB");

                var (after, afterFailure, _) = CheckOn(stackMb, universe, "const a: number[] = [1, 2].map(x => x * 2); const s: string = a.join();", null);
                Assert.Null(afterFailure);
                Assert.True(after!.Success, string.Join("\n", after.Diagnostics));
            }
        }
    }

    [Theory]
    [InlineData("interface N<T> { next: N<T[]> } declare const n: N<number>;")]
    [InlineData("type DP<T> = { [K in keyof T]?: DP<T[K]> }; interface I<T> { a: I<T[]>, b: I<[T]> } declare const n: DP<I<1>>;")]
    public void Reading_a_type_that_unfolds_without_end_after_a_clean_check_ends_as_documented(string source)
    {
        foreach (var stackMb in new[] { 1, 8, 256 })
        {
            var universe = new TypeUniverse();
            var (cell, failure, _) = CheckOn(stackMb, universe, source, null);
            Assert.Null(failure);
            Assert.True(cell!.Success, string.Join("\n", cell.Diagnostics));
            var type = cell.Declarations.Single(d => d.Name == "n").Type;

            var clock = Stopwatch.StartNew();
            var thread = new Thread(
                () =>
                {
                    try
                    {
                        Assert.NotEmpty(type.ToString());
                        Assert.Throws<NotSupportedException>(() => Schema.JsonSchema.From(type));

                        // a walk of the host's own is bounded by the host; a limit it meets is the documented one
                        var current = type;
                        for (var i = 0; i < 2_000 && current.Members.Count > 0; i++)
                        {
                            current = current.Members.Values.First().Type;
                        }
                    }
                    catch (Exception e) when (e is Types.TypeLimitException or InsufficientExecutionStackException)
                    {
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                },
                stackMb << 20);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed} on {stackMb} MB");

            var (after, afterFailure, _) = CheckOn(stackMb, universe, "const a: number[] = [1, 2].map(x => x * 2);", null);
            Assert.Null(afterFailure);
            Assert.True(after!.Success, string.Join("\n", after.Diagnostics));
        }
    }
}
