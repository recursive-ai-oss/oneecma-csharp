namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>An array literal read as a tuple keeps a literal where the tuple's element type asks for one.</summary>
public class TupleLiteralTests
{
    [Theory]
    [InlineData("let p: [number, 'l' | 'r'] = [1, 'l'];")]
    [InlineData("let p: ['l' | 'r', 'l' | 'r'] = ['r', 'l'];")]
    [InlineData("let p: [string, 1 | 2] = ['a', 1];")]
    [InlineData("let p: [number, true] = [1, true];")]
    [InlineData("let p: [number, 'l' | 'r']; p = [1, 'l'];")]
    [InlineData("function f(p: [number, 'l' | 'r']) {} f([1, 'l']);")]
    [InlineData("function f(): [number, 'l' | 'r'] { return [1, 'l']; }")]
    [InlineData("async function f(): Promise<[number, 'l' | 'r']> { return [1, 'l']; }")]
    [InlineData("const p: [number, 'l' | 'r'][] = [[1, 'l'], [2, 'r']];")]
    [InlineData("const p: { t: [number, 'l' | 'r'] } = { t: [1, 'l'] };")]
    [InlineData("const p: Record<string, [number, 'l' | 'r']> = { x: [1, 'l'] };")]
    [InlineData("const m = new Map<string, 'l' | 'r'>([['a', 'l'], ['b', 'r']]);")]
    [InlineData("const p: readonly [number, 'l' | 'r'] = [1, 'l'];")]
    [InlineData("const p: [number, ('l' | 'r')?] = [1, 'l'];")]
    [InlineData("declare const c: boolean; const p: [number, 'l' | 'r'] = [1, c ? 'l' : 'r'];")]
    [InlineData("const p: [1, 'a'] | [2, 'b'] = [2, 'b'];")]
    [InlineData("const p: [string, ...('l' | 'r')[]] = ['x', 'l', 'r'];")]
    [InlineData("const p: [...('l' | 'r')[], number] = ['l', 'r', 3];")]
    [InlineData("function f<T extends string[]>(x: [...T]): T { return x; } const p: ['a', 'b'] = f(['a', 'b']);")]
    public void LiteralIsKeptWhereAsked(string source) => C.Clean(source);

    [Theory]
    [InlineData("let p: [number, 'l' | 'r'] = [1, 'x'];")]
    [InlineData("let p: [string, 1 | 2] = ['a', 3];")]
    [InlineData("let p: [number, true] = [1, false];")]
    [InlineData("function f(p: [number, 'l' | 'r']) {} f([1, 'x']);", "TS2345")]
    [InlineData("function f(): [number, 'l' | 'r'] { return [1, 'x']; }")]
    [InlineData("const p: [number, 'l' | 'r'][] = [[1, 'l'], [2, 'x']];")]
    [InlineData("const p: [1, 'a'] | [2, 'b'] = [2, 'x'];")]
    [InlineData("const p: [string, ...('l' | 'r')[]] = ['x', 'l', 'x'];")]
    [InlineData("const m = new Map<string, 'l' | 'r'>([['a', 'x']]);", "TS2345")]
    [InlineData("let s: string = 'l'; const p: [number, 'l' | 'r'] = [1, s];")]
    public void WrongValueIsStillReported(string source, string code = "TS2322") => C.Fails(source, code, 1);

    [Theory]
    [InlineData("function f<T>(p: [string, T]) { return p[1]; } let v = f(['a', 'q']); v = 'other';")]
    [InlineData("let p: [number, string] = [1, 'a']; p[1] = 'b';")]
    public void LiteralIsWidenedWhereNotAsked(string source) => C.Clean(source);
}
