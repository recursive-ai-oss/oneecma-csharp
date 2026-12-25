namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class OwnInitializerTests
{
    private const string Declarations = "declare function memoize<A extends unknown[], R>(fn: (...args: A) => R, key?: (args: A) => string): (...args: A) => R;\n";

    [Theory]
    [InlineData("const b = memoize((n: number): boolean => [1].some(w => b(n - w)));")]
    [InlineData("const words = memoize((text: string, d: string[]): boolean => text === '' || d.some(w => text.startsWith(w) && words(text.slice(w.length), d)), ([text]) => text);")]
    [InlineData("const f = memoize((n: number): number => [1].map(w => f(n - w)).length);")]
    [InlineData("const g = memoize(function (n: number): boolean { return [1].every(function (w) { return g(n - w); }); });")]
    public void A_body_whose_type_is_written_may_call_the_result(string src) => C.Clean(Declarations + src);

    [Theory]
    [InlineData("const f = memoize((n: number) => n > 0 && f(n - 1));", "TS7022")]
    [InlineData("const f = memoize((n: number) => [1].map(w => f(n - w)));", "TS7022")]
    [InlineData("const f = memoize((n: number): boolean => { const s: string = 1; return true; });", "TS2322")]
    public void A_type_that_depends_on_itself_is_still_reported(string src, string code) => C.Fails(Declarations + src, code, 2);
}
