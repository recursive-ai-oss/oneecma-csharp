namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class OpenComparisonTests
{
    [Theory]
    [InlineData("function f<T, K extends keyof T>(d: T, k: K) { return d[k] as number; }")]
    [InlineData("type NumberKeys<T> = { [K in keyof T]: T[K] extends number ? K : never }[keyof T]; function f<T>(d: T, k: NumberKeys<T>) { return 1 + (d[k] as number); }")]
    [InlineData("function f<T extends { a: string }, K extends keyof T>(d: T, k: K) { return d[k] as number; }")]
    [InlineData("function f<T extends Record<string, unknown>>(d: T, k: keyof T) { return d[k] as { a: number }; }")]
    [InlineData("function f<T>(d: Partial<T>, k: keyof T) { return d[k] as number; }")]
    [InlineData("function f<T>(d: T) { d as number; d as string[]; return 1 as T; }")]
    [InlineData("function f<T, K extends keyof T>(d: T, k: K) { if (d[k] === 1 || d === 2) return 5 as T[K]; switch (d[k]) { case 'a': return d[k]; } return d[k]; }")]
    public void What_nothing_bounds_may_be_anything(string src) => C.Clean(src);

    [Theory]
    [InlineData("function f<T extends string>(d: T) {\nreturn d as number; }", "TS2352")]
    [InlineData("function f<T extends Record<string, string>, K extends keyof T>(d: T, k: K) {\nreturn d[k] as number; }", "TS2352")]
    [InlineData("function f<T extends { x: number }>(d: T) {\nreturn d['x'] as string; }", "TS2352")]
    [InlineData("function f<T, U>(d: T) {\nreturn d as U; }", "TS2352")]
    [InlineData("function f<T extends object>(d: T) {\nreturn d as number; }", "TS2352")]
    [InlineData("function f<T>(d: keyof T) {\nreturn d as boolean; }", "TS2352")]
    [InlineData("function f<T>(d: T[]) {\nreturn d as number; }", "TS2352")]
    [InlineData("function f<T extends string>(d: T) {\nreturn d === 1; }", "TS2367")]
    public void A_bound_is_still_held_to(string src, string code) => C.Fails(src, code, 2);
}
